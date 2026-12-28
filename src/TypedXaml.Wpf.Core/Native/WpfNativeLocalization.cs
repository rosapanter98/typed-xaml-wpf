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
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Compile-time checked <c>{tx:Loc Key}</c> / <c>{Loc Key}</c> localization backed by a <c>tx:LocSource</c> resource class.</summary>
internal sealed partial class WpfNativeLocalization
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
    private readonly List<(int Line, int Column, IPropertySymbol Property, int Arguments)> usages = new();
    private readonly CancellationToken cancellationToken;
    private string? typeName;

    // Formatted uses are already counted by the normal MultiBinding emitter.
    internal int Count => usages.Count(usage => usage.Arguments == 0);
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
        this.cancellationToken = cancellationToken;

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
            if (resolved is null)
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

    internal bool TryRewrite(XamlPropertyAssignment assignment, BindingContext valueContext,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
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

        if (markup.Arguments.Length > 1 && valueContext.NativePathQuery is { SupportsEditor37: false })
            return true;

        if (markup.Arguments.Length == 0 || (markup.Arguments[0].IsNamed &&
            (markup.Arguments[0].Name != "Key" || markup.Arguments.Length != 1)))
        {
            Report(assignment, "Use tx:Loc with one literal key or a positional key followed by property paths.");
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

        if (!TryReadArguments(assignment, markup, out var arguments)) return true;

        if (sourceType is null)
        {
            if (!hasLocSourceError)
                Report(assignment, "tx:Loc requires a tx:LocSource attribute on the root element (for example, tx:LocSource=\"local:Strings\").");
            return true;
        }

        if (valueContext.NativePathQuery is { SupportsEditor36: true, Members: { } queryMembers, ProbeMember: { } marker } query &&
            string.Equals(key, marker, StringComparison.Ordinal))
        {
            foreach (var candidate in EnumeratePublicStaticStringProperties(sourceType, context.Compilation))
            {
                if (candidate.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                    queryMembers.Add(candidate);
            }
            return true;
        }

        if (FindPublicStaticProperty(sourceType, key, context.Compilation) is { Type.SpecialType: SpecialType.System_String } property)
        {
            valueContext.NativePathQuery?.RecordLocalization?.Invoke(assignment, rawToken, sourceType, property);
            if (arguments.Length > 0)
                BindFormat(assignment, valueContext, property.Name, arguments, bindings);
            usages.Add((assignment.Line, assignment.Column, property, arguments.Length));
            return true;
        }

        var spelling = new WpfPropertySpelling(key);
        string? prefixMatch = null;
        var prefixTied = false;
        foreach (var candidate in EnumeratePublicStaticStringProperties(sourceType, context.Compilation))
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

    internal void Apply(string prefix, bool isDesignerPreview,
        IReadOnlyDictionary<(int Line, int Column), XAttribute[]>? attributes)
    {
        locSourceAttribute?.Remove();
        if (usages.Count == 0) return;

        attributes ??= root.DescendantsAndSelf().Attributes()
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

        foreach (var (line, column, property, arguments) in usages)
        {
            if (!isDesignerPreview && arguments != 0) continue;
            if (!attributes.TryGetValue((line, column), out var matches) || matches.Length != 1 ||
                matches[0].Document != root.Document)
            {
                context.Diagnostics.Add(new DiagnosticInfo(DiagnosticId,
                    "Cannot identify exactly one original XAML attribute for this tx:Loc value.",
                    context.Document.FilePath, line, column, true));
                continue;
            }

            matches[0].Value = isDesignerPreview
                ? property.Name
                : "{" + prefix + ":" + TypeName + " Key=" + property.Name + "}";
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
        var resourceNames = EmitResourceNames(sourceType);
        var lookup = resourceNames is null ? "key" : "ResourceName(key)";
        var formats = usages.Any(usage => usage.Arguments != 0);

        var body = $$"""
            public sealed class {{name}} : global::System.Windows.Data.Binding
            {
                private static readonly global::System.Windows.Data.IValueConverter LocConverter = new LocValueConverter();
                {{(formats ? "internal static readonly global::System.Windows.Data.IMultiValueConverter Formatter = (global::System.Windows.Data.IMultiValueConverter)LocConverter;" : "")}}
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

                private sealed class LocValueConverter : global::System.Windows.Data.IValueConverter{{(formats ? ", global::System.Windows.Data.IMultiValueConverter" : "")}}
                {
                    public object Convert(object value, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)
                    {
                        var key = parameter as string;
                        if (key == null) return string.Empty;
                        return ReadText(key, LanguageCulture(value, culture));
                    }

                    private static global::System.Globalization.CultureInfo LanguageCulture(object value, global::System.Globalization.CultureInfo culture)
                    {
                        var language = value as global::System.Windows.Markup.XmlLanguage;
                        if (language != null)
                        {
                            try { return language.GetSpecificCulture(); }
                            catch (global::System.InvalidOperationException) { }
                        }
                        return culture;
                    }

                    private static string ReadText(string key, global::System.Globalization.CultureInfo locCulture)
                    {
                        global::System.Resources.ResourceManager manager = {{sourceTypeName}}.ResourceManager;
                        var text = manager == null ? null : manager.GetString({{lookup}}, locCulture);
                        return text != null ? text : key;
                    }

                    public object ConvertBack(object value, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)
                    {
                        return global::System.Windows.Data.Binding.DoNothing;
                    }

            {{(formats ? FormatConverter : "")}}
            {{resourceNames}}
                }
            }
            """;

        return string.IsNullOrEmpty(escapedNamespace)
            ? "// <auto-generated/>\n" + body + "\n"
            : "// <auto-generated/>\nnamespace " + escapedNamespace + "\n{\n" + body + "\n}\n";
    }

    // ResGen can expose "Save.Button" as Save_Button. Keep XAML and editor spans
    // on the property name, and use the underlying key only for ResourceManager.
    private string? EmitResourceNames(INamedTypeSymbol type)
    {
        var manager = FindPublicStaticProperty(type, "ResourceManager", context.Compilation);
        if (manager is null) return null;
        var cases = new List<string>();
        SemanticModel? model = null;
        foreach (var property in usages.Select(u => u.Property).Distinct<IPropertySymbol>(SymbolEqualityComparer.Default))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ResourceKey(property, manager, ref model) is { } key && key != property.Name)
                cases.Add("case " + CodeGenUtilities.EscapeStringLiteral(property.Name) +
                    ": return " + CodeGenUtilities.EscapeStringLiteral(key) + ";");
        }
        if (cases.Count == 0) return null;
        return $$"""
                    private static string ResourceName(string key)
                    {
                        switch (key)
                        {
                            {{string.Join("\n                ", cases)}}
                            default: return key;
                        }
                    }
            """;
    }

    // Only follow a single source-visible GetString call on this exact
    // manager. Never run a getter or infer a resource name from underscores.
    private string? ResourceKey(IPropertySymbol property, IPropertySymbol manager, ref SemanticModel? model)
    {
        var expression = GetterExpression(property, cancellationToken);
        ExpressionSyntax? fallback = null;
        while (expression is not null)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parentheses:
                    expression = parentheses.Expression;
                    continue;
                case PostfixUnaryExpressionSyntax suppressed when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    expression = suppressed.Operand;
                    continue;
                case BinaryExpressionSyntax coalesce when fallback is null && coalesce.IsKind(SyntaxKind.CoalesceExpression):
                    fallback = coalesce.Right;
                    expression = coalesce.Left;
                    continue;
            }
            break;
        }
        if (expression is not InvocationExpressionSyntax call || !context.Compilation.ContainsSyntaxTree(call.SyntaxTree))
            return null;
        // Most generated properties already use their CLR name verbatim.
        if (call.ArgumentList.Arguments.FirstOrDefault() is
                { NameColon: null, Expression: LiteralExpressionSyntax { Token.Value: string literal } } && literal == property.Name)
            return null;
        // Designer properties normally share a single generated .cs file.
        if (model?.SyntaxTree != call.SyntaxTree)
            model = context.Compilation.GetSemanticModel(call.SyntaxTree);
        // A second lookup or computed fallback may select a different resource.
        if (fallback is not null && model.GetConstantValue(fallback, cancellationToken) is not { HasValue: true, Value: string })
            return null;
        if (model.GetOperation(call, cancellationToken) is not
                IInvocationOperation { TargetMethod.Name: "GetString", Instance: IPropertyReferenceOperation receiver } invocation ||
            !SymbolEqualityComparer.Default.Equals(receiver.Property, manager))
            return null;
        var method = invocation.TargetMethod;
        while (method.OverriddenMethod is { } parent) method = parent;
        if (!SymbolEqualityComparer.Default.Equals(method.ContainingType,
                context.Compilation.GetTypeByMetadataName("System.Resources.ResourceManager")))
            return null;
        return invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value.ConstantValue is
            { HasValue: true, Value: string name } ? name : null;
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
        INamedTypeSymbol? resolved;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(token, ':', out var prefix, out var localName))
        {
            if (!string.Equals(token, prefix + ":" + localName, StringComparison.Ordinal) ||
                localName.Length == 0 ||
                !rootContext.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace))
                return null;

            resolved = TypeResolver.ResolveTypeSymbol(xmlNamespace, localName, ImmutableArray<string>.Empty, rootContext);
        }
        else
        {
            resolved = TypeResolver.ResolveTypeToken(token, rootContext) as INamedTypeSymbol;
        }

        if (resolved is null || resolved.TypeKind == TypeKind.Error || resolved.IsGenericType ||
            !rootContext.Compilation.IsSymbolAccessibleWithin(resolved, rootContext.Compilation.Assembly))
            return null;
        for (var current = resolved; current is not null; current = current.ContainingType)
            if (current.IsFileLocal || IsObsoleteError(current))
                return null;
        return resolved;
    }

    private static bool HasPublicStaticResourceManager(INamedTypeSymbol type, Compilation compilation)
    {
        var manager = FindPublicStaticProperty(type, "ResourceManager", compilation);
        return manager is { Type: INamedTypeSymbol propertyType, GetMethod: { } getter } &&
            !IsObsoleteError(manager) && !IsObsoleteError(getter) &&
            compilation.GetTypeByMetadataName("System.Resources.ResourceManager") is { } resourceManagerType &&
            TypeMemberFinder.IsSameOrDerivedFrom(propertyType, resourceManagerType);
    }

    private static bool IsObsoleteError(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute" &&
            a.ConstructorArguments.Length == 2 && a.ConstructorArguments[1].Value is true);

    internal static INamedTypeSymbol? TryResolveSourceType(XElement root, BindingContext rootContext)
    {
        var declarations = root.Attributes()
            .Where(attribute => IsDeclaration(attribute.Name.NamespaceName, attribute.Name.LocalName))
            .ToArray();
        if (declarations.Length != 1) return null;
        var token = declarations[0].Value.Trim();
        if (token.Length == 0) return null;
        var resolved = ResolveSourceType(token, rootContext);
        return resolved is not null && HasPublicStaticResourceManager(resolved, rootContext.Compilation) ? resolved : null;
    }

    // First resolve the name as seen from generated code, then check its shape.
    // An accessible field or wrong-typed property hides a base key. A private member does not.
    private static bool VisibleInLookup(ISymbol member, Compilation compilation) =>
        member.CanBeReferencedByName && member is not INamedTypeSymbol { Arity: > 0 } &&
        compilation.IsSymbolAccessibleWithin(member, compilation.Assembly);

    private static IPropertySymbol? PublicStaticProperty(ISymbol member) =>
        member is IPropertySymbol
        {
            IsStatic: true, IsIndexer: false, IsAbstract: false, IsVirtual: false,
            DeclaredAccessibility: Accessibility.Public, GetMethod.DeclaredAccessibility: Accessibility.Public
        } property ? property : null;

    private static IPropertySymbol? FindPublicStaticProperty(INamedTypeSymbol type, string name, Compilation compilation)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers(name))
                if (VisibleInLookup(member, compilation))
                    return PublicStaticProperty(member);
        }
        return null;
    }

    private static ExpressionSyntax? GetterExpression(IPropertySymbol property, CancellationToken cancellationToken)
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

        return expression;
    }

    internal static string? TryExtractDefaultLiteral(IPropertySymbol property, CancellationToken cancellationToken)
    {
        var expression = GetterExpression(property, cancellationToken);
        if (expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            return literal.Token.ValueText;
        if (expression is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression, Right: LiteralExpressionSyntax fallback } &&
            fallback.IsKind(SyntaxKind.StringLiteralExpression))
            return fallback.Token.ValueText;
        return null;
    }

    internal static IEnumerable<string> EnumeratePublicStaticStringProperties(INamedTypeSymbol type, Compilation compilation)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (VisibleInLookup(member, compilation) && seen.Add(member.Name) &&
                    PublicStaticProperty(member)?.Type.SpecialType == SpecialType.System_String)
                    yield return member.Name;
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
