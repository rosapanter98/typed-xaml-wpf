using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.ExpressionSemantics;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;

namespace TypedXaml.Wpf.Core.Binding;

internal static class MarkupExtensionResolver
{
    private static readonly MarkupExpressionParser MarkupParser = new();

    internal static (string ValueExpression, ResolvedValueKind ValueKind, ImmutableArray<ResolvedProvidedMarkupArgument> ProvidedArguments) ConvertAssignmentValue(
        string rawValue,
        BindingContext context,
        int line,
        int column,
        ITypeSymbol? targetType = null,
        IPropertySymbol? targetProperty = null)
    {
        // WPF attributes remove one escape only at index zero. Retain literal
        // provenance so decoded braces cannot become active markup in emission.
        if (rawValue.StartsWith("{}", StringComparison.Ordinal))
            return ConvertLiteralAssignmentValue(rawValue, context, line, column, targetType, targetProperty, literalText: true);

        if (WpfExpressionOptions.ContainsMarker(rawValue, context))
        {
            WpfExpressionBinding.Report(context, line, column,
                "Use the expression directly on a supported property, not inside another value or binding option.");
            return ("null", ResolvedValueKind.Literal, default);
        }
        if (WpfCompiledBinding.ContainsMarker(rawValue, context))
        {
            WpfCompiledBinding.Report(context, line, column,
                "Use the marker directly on a supported dependency property, not inside another value or binding option.");
            return ("null", ResolvedValueKind.Literal, default);
        }
        if (TryParseCsPrefixExpression(rawValue, out var csharpPrefixedExpression))
        {
            return (csharpPrefixedExpression, ResolvedValueKind.MarkupExtension, default);
        }

        if (MarkupParser.TryParseMarkupExtension(rawValue, out var markupInfo))
        {
            var markupKind = WpfMarkupExtensionSemantics.Classify(markupInfo.Name, context);
            switch (markupKind)
            {
                case XamlMarkupExtensionKind.Null:
                    return ("null", ResolvedValueKind.Literal, default);
                // Detect {Binding ...} — keep the raw XAML string as ValueExpression so the emitter
                // can parse it and emit a SetBinding call.
                // Pre-process named args that are unknown markup extensions (e.g. Converter={ns:Foo})
                // so the emitter can resolve them at runtime.
                case XamlMarkupExtensionKind.Binding:
                    if (!WpfBindingOptions.Validate(markupInfo, context, line, column) && WpfBindingOptions.IsGeneratedCSharp(context))
                        return ("{Binding}", ResolvedValueKind.Binding, default);
                    var binding = PreprocessBindingNamedArgs(rawValue, markupInfo, context, line, column);
                    return (binding.ValueExpression, ResolvedValueKind.Binding, binding.ProvidedArguments);
                // Detect {TemplateBinding ...} — keep the raw XAML string so the emitter can emit
                // a SetBinding call with RelativeSource.TemplatedParent.
                case XamlMarkupExtensionKind.TemplateBinding:
                    return (rawValue, ResolvedValueKind.TemplateBinding, default);
                case XamlMarkupExtensionKind.RelativeSource:
                    if (!WpfBindingOptions.ValidateUniqueNamedArguments(markupInfo, "RelativeSource", context, line, column))
                        return ("default(object)", ResolvedValueKind.ProvidedValue, default);
                    if (WpfBindingOptions.IsGeneratedCSharp(context))
                    {
                        ImmutableArray<ResolvedProvidedMarkupArgument>.Builder? arguments = null;
                        BindRelativeSourceArguments(markupInfo, null, context, line, column, ref arguments);
                        var provided = arguments?.ToImmutable() ?? default;
                        if (!WpfRelativeSourceOptions.ValidateLiteralConflicts(markupInfo, provided, context, line, column))
                            return ("default(global::System.Windows.Data.RelativeSource)", ResolvedValueKind.Literal, default);
                        return (Emission.CodeGenUtilities.EscapeStringLiteral(rawValue), ResolvedValueKind.Literal, provided);
                    }
                    return (Emission.CodeGenUtilities.EscapeStringLiteral(
                        NormalizeRelativeSourceMarkup(rawValue, markupInfo, context, line, column)), ResolvedValueKind.Literal, default);
                case XamlMarkupExtensionKind.StaticResource:
                case XamlMarkupExtensionKind.DynamicResource:
                    return (Emission.CodeGenUtilities.EscapeStringLiteral(
                        NormalizeResourceKeyMarkup(rawValue, markupInfo, context, line, column)), ResolvedValueKind.Literal, default);
                case XamlMarkupExtensionKind.Type:
                    if (TryConvertTypeMarkupExtension(markupInfo, context, out var typeExpression))
                    {
                        return (typeExpression, ResolvedValueKind.MarkupExtension, default);
                    }

                    ReportUnresolvedType(context, rawValue, line, column);
                    return ("null", ResolvedValueKind.Literal, default);
                case XamlMarkupExtensionKind.CSharp:
                    if (TryParseInlineCSharpExpression(rawValue, context, out var csharpExpression))
                    {
                        return (csharpExpression, ResolvedValueKind.MarkupExtension, default);
                    }

                    break;
                case XamlMarkupExtensionKind.Static:
                    if (context.Document.IsClassBacked && context.Compilation.Language == LanguageNames.CSharp)
                    {
                        var value = WpfStaticMemberBinder.BindMarkup(markupInfo, context, line, column);
                        return (value.FactoryExpression!, ResolvedValueKind.ProvidedValue, default);
                    }
                    // Try to qualify {x:Static p:ClassName.Member} with full namespace info
                    // Try the full resolution method first
                    if (TryBuildStaticMarkupExtensionQualified(markupInfo, context, out var qualifiedStaticExpr))
                    {
                        return (qualifiedStaticExpr, ResolvedValueKind.Literal, default);
                    }
                    // Fall through to keep as literal string for emitter's x:Static resolver.
                    break;
                case XamlMarkupExtensionKind.Unknown:
                    if (WpfResourceKeySemantics.TryBindKnownKey(rawValue, context, line, column, out var resourceKeyExpression))
                        return (resourceKeyExpression, ResolvedValueKind.Literal, default);
                    // For unknown markup extensions that carry a namespace prefix (e.g.
                    // {core:Localize Key}), resolve the prefix to its XML namespace URI and
                    // encode all the information into the ValueExpression so the emitter can
                    // generate a runtime call to __WXSG_EvaluateUnknownMarkupExtension.
                    if (TryBuildUnknownMarkupExtensionEncoding(markupInfo, context, out var unknownMeEncoding, line, column))
                    {
                        return (unknownMeEncoding, ResolvedValueKind.Literal, default);
                    }

                    break;
            }

            // For non-CSharp markup extensions, keep the source text as a literal.
            // The emitter can later lower known forms (x:Type/x:Static/DynamicResource/etc.).
            return (Emission.CodeGenUtilities.EscapeStringLiteral(rawValue), ResolvedValueKind.Literal, default);
        }

        if (TryParseInlineCSharpExpression(rawValue, context, out var fallbackCsharpExpression))
        {
            return (fallbackCsharpExpression, ResolvedValueKind.MarkupExtension, default);
        }

        return ConvertLiteralAssignmentValue(rawValue, context, line, column, targetType, targetProperty);
    }

    internal static (string ValueExpression, ResolvedValueKind ValueKind, ImmutableArray<ResolvedProvidedMarkupArgument> ProvidedArguments) ConvertScalarTextValue(
        string text, BindingContext context, int line, int column, ITypeSymbol? targetType, IPropertySymbol? targetProperty) =>
        ConvertLiteralAssignmentValue(text, context, line, column, targetType, targetProperty, literalText: true, unescapeAttribute: false);

    private static (string ValueExpression, ResolvedValueKind ValueKind, ImmutableArray<ResolvedProvidedMarkupArgument> ProvidedArguments) ConvertLiteralAssignmentValue(
        string rawValue, BindingContext context, int line, int column,
        ITypeSymbol? targetType, IPropertySymbol? targetProperty, bool literalText = false, bool unescapeAttribute = true)
    {
        var value = literalText && unescapeAttribute ? MarkupExpressionEnvelopeSemantics.UnescapeEscapedLiteral(rawValue) : rawValue;
        var kind = literalText ? ResolvedValueKind.LiteralText : ResolvedValueKind.Literal;
        if (targetProperty is not null && WpfSetterPropertyLiteral.TryConvert(value, targetProperty, context, line, column, out var setterProperty))
            return (setterProperty, ResolvedValueKind.ProvidedValue, default);
        // Property converters already consume the original escape once; do not pass
        // decoded text here or a repeated leading pair would be removed twice.
        if (targetProperty is not null && WpfPropertyLiteralConverter.TryConvert(rawValue, targetProperty, context, line, column, out var propertyLiteral, unescapeAttribute, targetType))
            return (propertyLiteral, kind, default);
        if (targetType?.ToDisplayString() == "System.Type")
        {
            var resolvedType = TypeResolver.ResolveTypeToken(XamlQuotedValueSemantics.TrimAndUnquote(value), context);
            if (resolvedType is not null)
                return ("typeof(" + resolvedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")", kind, default);
            ReportUnresolvedType(context, value, line, column);
            return ("null", kind, default);
        }
        return (Emission.CodeGenUtilities.EscapeStringLiteral(value), kind, default);
    }

    private static void ReportUnresolvedType(BindingContext context, string value, int line, int column) =>
        context.Diagnostics.Add(new DiagnosticInfo("TX0204", "Cannot resolve XAML type value '" + value + "'.",
            context.Document.FilePath, line, column, true));

    internal static bool TryConvertTypeMarkupExtension(
        MarkupExtensionInfo markupInfo,
        BindingContext context,
        out string typeExpression)
    {
        typeExpression = string.Empty;
        string? rawTypeToken = null;

        if (markupInfo.NamedArguments.TryGetValue("Type", out var namedTypeToken) ||
            markupInfo.NamedArguments.TryGetValue("TypeName", out namedTypeToken))
        {
            rawTypeToken = namedTypeToken;
        }
        else if (markupInfo.PositionalArguments.Length > 0)
        {
            rawTypeToken = markupInfo.PositionalArguments[0];
        }

        if (rawTypeToken is null)
        {
            return false;
        }

        var typeToken = XamlQuotedValueSemantics.TrimAndUnquote(rawTypeToken).Trim();
        if (typeToken.Length == 0)
        {
            return false;
        }

        ITypeSymbol? resolvedType = null;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(typeToken, ':', out var prefix, out var xmlTypeName) &&
            context.XmlNamespaces.TryGetValue(prefix, out var prefixXmlNamespace))
        {
            resolvedType = TypeResolver.ResolveTypeSymbol(prefixXmlNamespace, xmlTypeName, ImmutableArray<string>.Empty, context);
        }

        resolvedType ??= TypeResolver.ResolveTypeToken(typeToken, context);
        if (resolvedType is null)
        {
            return false;
        }

        var displayName = resolvedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        typeExpression = "typeof(" + displayName + ")";
        return true;
    }

    internal static bool TryParseInlineCSharpExpression(
        string value,
        BindingContext context,
        out string csharpExpression)
    {
        csharpExpression = string.Empty;

        if (TryParseCsPrefixExpression(value, out csharpExpression))
        {
            return true;
        }

        if (context.CSharpExpressionsEnabled &&
            CSharpMarkupExpressionSemantics.TryParseMarkupExpression(
                value,
                context.ImplicitCSharpExpressionsEnabled,
                candidate =>
                {
                    if (!MarkupParser.TryParseMarkupExtension(candidate, out var info))
                    {
                        return false;
                    }

                    return WpfMarkupExtensionSemantics.Classify(info.Name, context) != XamlMarkupExtensionKind.CSharp;
                },
                out var rawParsedExpression,
                out _,
                out _))
        {
            csharpExpression = CSharpExpressionTextSemantics.NormalizeExpressionCode(rawParsedExpression);
            if (csharpExpression.Length > 0)
            {
                return true;
            }
        }

        if (!MarkupParser.TryParseMarkupExtension(value, out var markupExtension))
        {
            return false;
        }

        if (WpfMarkupExtensionSemantics.Classify(markupExtension.Name, context) != XamlMarkupExtensionKind.CSharp)
        {
            return false;
        }

        var rawMarkupExpression = string.Empty;
        if (markupExtension.NamedArguments.TryGetValue("Code", out var namedCode) ||
            markupExtension.NamedArguments.TryGetValue("Expression", out namedCode))
        {
            rawMarkupExpression = namedCode;
        }
        else if (markupExtension.PositionalArguments.Length > 0)
        {
            rawMarkupExpression = markupExtension.PositionalArguments[0];
        }

        if (string.IsNullOrWhiteSpace(rawMarkupExpression))
        {
            return false;
        }

        csharpExpression = CSharpExpressionTextSemantics.NormalizeExpressionCode(
            XamlQuotedValueSemantics.TrimAndUnquote(rawMarkupExpression));
        return csharpExpression.Length > 0;
    }

    internal static bool TryParseCsPrefixExpression(string value, out string csharpExpression)
    {
        csharpExpression = string.Empty;
        var trimmed = value.Trim();
        const string prefixedOpen = "{cs:";
        const string csharpOpen = "{csharp:";

        if (trimmed.EndsWith("}", StringComparison.Ordinal))
        {
            string? expression = null;
            if (trimmed.StartsWith(prefixedOpen, StringComparison.OrdinalIgnoreCase))
            {
                expression = trimmed.Substring(prefixedOpen.Length, trimmed.Length - prefixedOpen.Length - 1);
            }
            else if (trimmed.StartsWith(csharpOpen, StringComparison.OrdinalIgnoreCase))
            {
                expression = trimmed.Substring(csharpOpen.Length, trimmed.Length - csharpOpen.Length - 1);
            }

            if (expression is not null)
            {
                csharpExpression = CSharpExpressionTextSemantics.NormalizeExpressionCode(
                    XamlQuotedValueSemantics.TrimAndUnquote(expression.Trim()));
                if (csharpExpression.Length > 0)
                {
                    return true;
                }
            }
        }

        if (!MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(value, out var inner))
        {
            return false;
        }

        var trimmedInner = inner.TrimStart();
        const string csPrefix = "cs:";
        const string csharpPrefix = "csharp:";

        string expressionBody;
        if (trimmedInner.StartsWith(csPrefix, StringComparison.OrdinalIgnoreCase))
        {
            expressionBody = trimmedInner.Substring(csPrefix.Length);
        }
        else if (trimmedInner.StartsWith(csharpPrefix, StringComparison.OrdinalIgnoreCase))
        {
            expressionBody = trimmedInner.Substring(csharpPrefix.Length);
        }
        else
        {
            return false;
        }

        csharpExpression = CSharpExpressionTextSemantics.NormalizeExpressionCode(
            XamlQuotedValueSemantics.TrimAndUnquote(expressionBody.Trim()));
        return csharpExpression.Length > 0;
    }

    /// <summary>
    /// Encodes an unknown (custom) markup extension into a special literal string that the
    /// emitter can later decode and lower to a <c>__WXSG_EvaluateUnknownMarkupExtension</c>
    /// runtime call.
    ///
    /// Encoding format (fields separated by <c>'\x1f'</c> Unit Separator):
    /// <list type="bullet">
    ///   <item><c>'\x1e' + "wxsg-ume"</c> — marker (Record Separator + magic tag)</item>
    ///   <item>Resolved XML namespace URI</item>
    ///   <item>Local name of the extension (without prefix, without "Extension" suffix)</item>
    ///   <item>Zero or more positional args, each prefixed with <c>"p:"</c></item>
    ///   <item>Zero or more named args, each prefixed with <c>"n:"</c> in <c>Key=Value</c> form</item>
    /// </list>
    /// </summary>
    internal static bool TryBuildUnknownMarkupExtensionEncoding(
        MarkupExtensionInfo markupInfo,
        BindingContext context,
        out string encoding,
        int line = 1,
        int column = 1)
    {
        encoding = string.Empty;
        // Avoid emitting generator-only encodings into classless (raw) XAML documents.
        // Classless documents are embedded as raw XAML and parsed by WPF at runtime;
        // emitting a special generator encoding here would leak internal syntax into
        // the raw XAML. Let the build-time preprocessor handle any assembly
        // qualification for classless outputs.
        if (!context.Document.IsClassBacked)
        {
            return false;
        }
        var resolution = WpfMarkupExtensionSemantics.ResolveCustom(markupInfo.Name, context);
        if (resolution.Error is not null)
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0205", resolution.Error, context.Document.FilePath, line, column, true));
            encoding = "null";
            return true;
        }
        string nsUri;
        string localName;
        var exactType = resolution.Type is not null;
        if (resolution.Type is { } extensionType)
        {
            nsUri = "clr-namespace:" + (extensionType.ContainingNamespace.IsGlobalNamespace ? string.Empty : extensionType.ContainingNamespace.ToDisplayString()) +
                ";assembly=" + extensionType.ContainingAssembly.Name;
            localName = extensionType.MetadataName;
        }
        else
        {
            // An unresolved default-namespace token must not reach name-only RelativeSource lowering.
            if (WpfBindingOptions.IsGeneratedCSharp(context) && markupInfo.Name == "RelativeSource" &&
                context.XmlNamespaces.TryGetValue(string.Empty, out var defaultNamespace))
            {
                context.Diagnostics.Add(new DiagnosticInfo("TX0202",
                    "Cannot resolve markup extension 'RelativeSource' in XML namespace '" + defaultNamespace + "'.",
                    context.Document.FilePath, line, column, true));
                encoding = "null";
                return true;
            }
            if (!XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markupInfo.Name, ':', out var prefix, out localName) ||
                !context.XmlNamespaces.TryGetValue(prefix, out nsUri!) || string.IsNullOrEmpty(nsUri))
                return false;
        }

        var sb = new StringBuilder();
        sb.Append('\x1e');       // RS: marks the start of an unknown-ME encoding
        sb.Append(exactType ? "wxsg-ume-exact" : "wxsg-ume");
        sb.Append('\x1f');       // US: field separator
        sb.Append(nsUri);
        sb.Append('\x1f');
        sb.Append(localName);

        foreach (var arg in markupInfo.PositionalArguments)
        {
            sb.Append('\x1f');
            // Try to resolve the arg as a XAML type token (e.g. "controls:MainMenu").
            // If resolved, encode it with "t:" so the runtime helper can pass a Type
            // to the markup extension constructor instead of a raw string.
            var trimmedArg = XamlQuotedValueSemantics.TrimAndUnquote(arg).Trim();
            var resolvedArgType = TypeResolver.ResolveTypeToken(trimmedArg, context);
            if (resolvedArgType is not null)
            {
                var fqn = resolvedArgType.ToDisplayString(
                    Microsoft.CodeAnalysis.SymbolDisplayFormat.FullyQualifiedFormat)
                    .Replace("global::", string.Empty);
                sb.Append("t:");
                sb.Append(fqn);
            }
            else
            {
                sb.Append("p:");
                sb.Append(arg);
            }
        }

        foreach (var kvp in markupInfo.NamedArguments)
        {
            sb.Append('\x1f');
            sb.Append("n:");
            sb.Append(kvp.Key);
            sb.Append('=');
            var value = XamlQuotedValueSemantics.TrimAndUnquote(kvp.Value);
            // Parser normalization already decoded leaf escapes. Quotes and the
            // XAML literal marker are syntax, not data for the extension property.
            if (value.StartsWith("{}", StringComparison.Ordinal)) value = value.Substring(2);
            sb.Append(value);
        }

        encoding = Emission.CodeGenUtilities.EscapeStringLiteral(sb.ToString());
        return true;
    }

    internal static bool TryBuildStaticMarkupExtensionQualified(
        MarkupExtensionInfo markupInfo,
        BindingContext context,
        out string qualifiedExpr)
    {
        qualifiedExpr = string.Empty;

        // Do not produce inline clr-namespace/assembly encodings for classless/raw XAML
        // documents. Those files are intended to be loaded by WPF's native loader;
        // injecting generator-specific encodings would create invalid XAML.
        if (!context.Document.IsClassBacked)
        {
            return false;
        }

        try
        {
            // Extract the positional argument: {x:Static p:Converters.CollectionsToComposite} -> "p:Converters.CollectionsToComposite"
            if (markupInfo.PositionalArguments.Length == 0)
            {
                return false;
            }

            var memberToken = markupInfo.PositionalArguments[0];
            if (string.IsNullOrWhiteSpace(memberToken))
                return false;

            // Parse the member token to extract prefix and type+member: "p:Converters.CollectionsToComposite" -> ("p", "Converters.CollectionsToComposite")
            if (!XamlTokenSplitSemantics.TrySplitAtFirstSeparator(memberToken, ':', out var prefix, out var typeAndMember))
            {
                return false;
            }

            // Look up the XML namespace for this prefix
            if (!context.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace))
            {
                return false;
            }

            // Try to resolve the CLR namespace and assembly from the XML namespace
            string? clrNamespace = null;
            string? assemblyName = null;

            // Try direct clr-namespace: format first
            if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var directClrNs, out var directAsmName))
            {
                clrNamespace = directClrNs;
                assemblyName = directAsmName;
            }
            else
            {
                // Try XmlnsMap to resolve the namespace (this includes assembly XmlnsDefinition attributes)
                var mappings = context.XmlnsMap.TryGetNamespaces(xmlNamespace, out var namespaceMappings) ? namespaceMappings : null;
                if (mappings?.Any() == true)
                {
                    var firstMapping = mappings.First();
                    clrNamespace = firstMapping.ClrNamespace;
                    assemblyName = firstMapping.AssemblyName;
                }
            }

            // If we couldn't resolve the namespace, fall back to using the XML namespace URI
            // The emitter can later search assemblies with XmlnsDefinition attributes for this URI at runtime
            if (string.IsNullOrWhiteSpace(clrNamespace))
            {
                // Encode the XML namespace URI so emitter can look it up at runtime
                // Use "xmlns:" prefix to indicate this is an XML namespace lookup
                clrNamespace = $"xmlns:{Uri.EscapeDataString(xmlNamespace)}";
            }

            // Parse type and member: "Converters.CollectionsToComposite" -> ("Converters", "CollectionsToComposite")
            var lastDot = typeAndMember.LastIndexOf('.');
            if (lastDot <= 0 || lastDot >= typeAndMember.Length - 1)
                return false;

            var typeName = typeAndMember.Substring(0, lastDot);
            var memberName = typeAndMember.Substring(lastDot + 1);

            // Build the fully-qualified XAML format: "{x:Static clr-namespace:namespace;assembly=assemblyName:Type.Member}"
            // If clrNamespace starts with "xmlns:", the emitter knows to look up the XML namespace at runtime
            var asmPart = !string.IsNullOrWhiteSpace(assemblyName) ? $";assembly={assemblyName}" : string.Empty;
            qualifiedExpr = Emission.CodeGenUtilities.EscapeStringLiteral($"{{x:Static clr-namespace:{clrNamespace}{asmPart}:{typeName}.{memberName}}}");
            return true;
        }
        catch
        {
            // If anything fails, just return false and let the fallback handle it
            return false;
        }
    }

    internal static bool TryResolveStaticMarkupExtension(
        MarkupExtensionInfo markupInfo,
        BindingContext context,
        out string resolvedExpr)
    {
        resolvedExpr = string.Empty;

        // Extract the positional argument: {x:Static p:Converters.CollectionsToComposite} -> "p:Converters.CollectionsToComposite"
        if (markupInfo.PositionalArguments.Length == 0)
            return false;

        var memberToken = markupInfo.PositionalArguments[0];
        if (string.IsNullOrWhiteSpace(memberToken))
            return false;

        // Parse the member token to extract prefix and type+member: "p:Converters.CollectionsToComposite" -> ("p", "Converters.CollectionsToComposite")
        if (!XamlTokenSplitSemantics.TrySplitAtFirstSeparator(memberToken, ':', out var prefix, out var typeAndMember))
        {
            // No prefix, use the member token as-is
            typeAndMember = memberToken;
            prefix = string.Empty;
        }

        // Resolve the XML namespace prefix to a list of CLR namespaces
        string? xmlNamespace = null;
        if (!string.IsNullOrWhiteSpace(prefix) && context.XmlNamespaces.TryGetValue(prefix, out var prefixXmlNamespace))
        {
            xmlNamespace = prefixXmlNamespace;
        }

        // Parse type and member: "Converters.CollectionsToComposite" -> ("Converters", "CollectionsToComposite")
        var lastDot = typeAndMember.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= typeAndMember.Length - 1)
            return false;

        var typeName = typeAndMember.Substring(0, lastDot);
        var memberName = typeAndMember.Substring(lastDot + 1);

        // Resolve the type name using the namespace(s)
        INamedTypeSymbol? resolvedType = null;

        if (!string.IsNullOrWhiteSpace(xmlNamespace))
        {
            // Use the resolved XML namespace to find the type
            resolvedType = TypeResolver.ResolveTypeSymbol(xmlNamespace!, typeName, ImmutableArray<string>.Empty, context);
        }
        else if (!string.IsNullOrWhiteSpace(prefix))
        {
            // Prefix was present but not in XmlNamespaces (unexpected), fall back to unqualified lookup
            // Try to resolve by searching all loaded types (fallback path)
        }
        else
        {
            // No prefix, try to resolve in known WPF namespaces
            var knownNamespaces = new[] {
                "System.Windows",
                "System.Windows.Automation",
                "System.Windows.Controls",
                "System.Windows.Controls.Primitives",
                "System.Windows.Documents",
                "System.Windows.Input",
                "System.Windows.Media",
                "System.Windows.Media.Animation",
                "System.Windows.Navigation",
                "System.Windows.Shapes"
            };

            foreach (var ns in knownNamespaces)
            {
                resolvedType = TypeResolver.ResolveTypeSymbol(ns, typeName, ImmutableArray<string>.Empty, context);
                if (resolvedType is not null)
                    break;
            }
        }

        if (resolvedType is null)
            return false;

        // Build the fully-qualified XAML namespace reference: "x:Static clr-namespace:XStaticCustomNsSample;assembly=XStaticCustomNsSample:Converters.CollectionsToComposite"
        // This format can be resolved later by the emitter's __WXSG_ResolveXStatic without needing runtime XmlnsDefinition lookup
        var assemblyName = resolvedType.ContainingAssembly?.Name ?? string.Empty;
        var namespaceName = resolvedType.ContainingNamespace?.ToDisplayString() ?? string.Empty;

        // Format as {x:Static clr-namespace:namespace;assembly=assemblyName:TypeName.MemberName}
        // The emitter will parse this as: extract namespace from before ';', extract member from after final ':'
        resolvedExpr = Emission.CodeGenUtilities.EscapeStringLiteral($"{{x:Static clr-namespace:{namespaceName};assembly={assemblyName}:{resolvedType.Name}.{memberName}}}");
        return true;
    }

    private static (string ValueExpression, ImmutableArray<ResolvedProvidedMarkupArgument> ProvidedArguments) PreprocessBindingNamedArgs(
        string rawValue, MarkupExtensionInfo bindingInfo, BindingContext context, int line, int column)
    {
        // Classless documents retain native XAML, including nested extensions.
        if (!context.Document.IsClassBacked) return (rawValue, default);

        Dictionary<int, string>? replacements = null;
        ImmutableArray<ResolvedProvidedMarkupArgument>.Builder? provided = null;
        foreach (var argument in bindingInfo.Arguments)
        {
            var argRaw = argument.RawValue ?? argument.Value.Trim();
            if (!MarkupParser.TryParseMarkupExtension(argRaw, out var nestedInfo))
            {
                var enumType = argument.IsNamed ? WpfBindingOptions.GetKind(argument.Name!) switch
                {
                    WpfBindingOptionKind.Mode => "System.Windows.Data.BindingMode",
                    WpfBindingOptionKind.UpdateSourceTrigger => "System.Windows.Data.UpdateSourceTrigger",
                    _ => null
                } : null;
                if (enumType is not null && context.Compilation.Language == LanguageNames.CSharp)
                {
                    var expression = WpfBindingEnumLiteral.Bind(argument.Value, enumType, "Binding option '" + argument.Name + "'",
                        context, line, column);
                    provided ??= ImmutableArray.CreateBuilder<ResolvedProvidedMarkupArgument>();
                    provided.Add(new ResolvedProvidedMarkupArgument(argument.Name, ImmutableArray.Create(argument.Position), expression));
                }
                continue;
            }
            var kind = WpfMarkupExtensionSemantics.Classify(nestedInfo.Name, context);
            if (!argument.IsNamed && kind != XamlMarkupExtensionKind.Static) continue;

            string? normalizedArgument = null;
            switch (kind)
            {
                case XamlMarkupExtensionKind.Type:
                    if (TryNormalizeBindingTypeMarkupExtension(argRaw, nestedInfo, context, out var normalizedTypeMarkup))
                        normalizedArgument = normalizedTypeMarkup;
                    else ReportUnresolvedType(context, argRaw, line, column);
                    break;
                case XamlMarkupExtensionKind.RelativeSource:
                    if (context.Compilation.Language == LanguageNames.CSharp)
                        BindRelativeSourceArguments(nestedInfo, argument.Position, context, line, column, ref provided);
                    normalizedArgument = NormalizeRelativeSourceMarkup(argRaw, nestedInfo, context, line, column);
                    break;
                case XamlMarkupExtensionKind.StaticResource:
                case XamlMarkupExtensionKind.DynamicResource:
                    normalizedArgument = NormalizeResourceKeyMarkup(argRaw, nestedInfo, context, line, column);
                    break;
                case XamlMarkupExtensionKind.Static:
                    if (context.Compilation.Language == LanguageNames.CSharp)
                    {
                        var value = WpfStaticMemberBinder.BindMarkup(nestedInfo, context, line, column);
                        provided ??= ImmutableArray.CreateBuilder<ResolvedProvidedMarkupArgument>();
                        provided.Add(new ResolvedProvidedMarkupArgument(argument.Name, ImmutableArray.Create(argument.Position), value.FactoryExpression!));
                    }
                    else if (TryBuildStaticMarkupExtensionQualified(nestedInfo, context, out var staticValue) &&
                        Emission.CodeGenUtilities.TryUnquote(staticValue, out var normalizedStatic))
                        normalizedArgument = normalizedStatic;
                    break;
                case XamlMarkupExtensionKind.Unknown:
                    if (TryBuildUnknownMarkupExtensionEncoding(nestedInfo, context, out var encoding, line, column) &&
                        Emission.CodeGenUtilities.TryUnquote(encoding, out var normalizedUnknown))
                        normalizedArgument = normalizedUnknown;
                    break;
            }
            if (normalizedArgument is not null && normalizedArgument != argRaw)
            {
                replacements ??= new Dictionary<int, string>();
                replacements[argument.Position] = normalizedArgument;
            }
        }
        return (RewriteMarkupArguments(rawValue, bindingInfo, replacements),
            provided is null ? default : provided.ToImmutable());
    }

    internal static string RewriteMarkupArguments(string rawValue, MarkupExtensionInfo markup,
        Dictionary<int, string>? replacements, int? omitPosition = null)
    {
        if ((replacements is null || replacements.Count == 0) && omitPosition is null) return rawValue;

        // Preserve lexical values until the emitter's single parse. Replacing a
        // matching substring would also rewrite opaque data in other arguments.
        var result = new StringBuilder().Append('{').Append(markup.Name);
        var first = true;
        foreach (var argument in markup.Arguments)
        {
            if (argument.Position == omitPosition) continue;
            result.Append(first ? " " : ", ");
            first = false;
            if (argument.IsNamed) result.Append(argument.Name).Append('=');
            result.Append(replacements is not null && replacements.TryGetValue(argument.Position, out var replacement)
                ? replacement : argument.RawValue ?? argument.Value);
        }
        return result.Append('}').ToString();
    }

    private static void BindRelativeSourceArguments(MarkupExtensionInfo relativeSource, int? parentPosition,
        BindingContext context, int line, int column, ref ImmutableArray<ResolvedProvidedMarkupArgument>.Builder? provided)
    {
        if (relativeSource.PositionalArguments.Length is not (0 or 1 or 3))
            context.Diagnostics.Add(new DiagnosticInfo("TX0202", "RelativeSource accepts zero, one or three positional arguments.",
                context.Document.FilePath, line, column, true));
        var positionalIndex = 0;
        foreach (var argument in relativeSource.Arguments)
        {
            var position = argument.IsNamed ? -1 : positionalIndex++;
            var typeArgument = argument.IsNamed ? argument.Name == "AncestorType" : position == 1;
            var modeArgument = argument.IsNamed ? argument.Name == "Mode" : position == 0;
            if (argument.IsNamed && argument.Name is not ("Mode" or "AncestorType" or "AncestorLevel"))
                context.Diagnostics.Add(new DiagnosticInfo("TX0202", "Unsupported RelativeSource option '" + argument.Name + "'.",
                    context.Document.FilePath, line, column, true));
            string? expression = null;
            if (MarkupParser.TryParseMarkupExtension(argument.RawValue ?? argument.Value, out var nested))
            {
                var kind = WpfMarkupExtensionSemantics.Classify(nested.Name, context);
                if (kind == XamlMarkupExtensionKind.Static)
                    expression = WpfStaticMemberBinder.BindMarkup(nested, context, line, column).FactoryExpression;
                else if (kind == XamlMarkupExtensionKind.Type)
                {
                    if (TryConvertTypeMarkupExtension(nested, context, out var typeExpression)) expression = typeExpression;
                    else ReportUnresolvedType(context, argument.Value, line, column);
                }
                else if (kind == XamlMarkupExtensionKind.Unknown)
                    context.Diagnostics.Add(new DiagnosticInfo("TX0202",
                        "Unsupported nested markup extension '" + nested.Name + "' in RelativeSource. Use x:Type or x:Static for typed values.",
                        context.Document.FilePath, line, column, true));
            }
            else if (modeArgument)
                expression = WpfBindingEnumLiteral.Bind(argument.Value, "System.Windows.Data.RelativeSourceMode",
                    "RelativeSource option 'Mode'", context, line, column);
            else if (typeArgument)
            {
                var type = TypeResolver.ResolveTypeToken(XamlQuotedValueSemantics.TrimAndUnquote(argument.Value), context);
                if (type is null) ReportUnresolvedType(context, argument.Value, line, column);
                else expression = "typeof(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")";
            }
            if (expression is null) continue;
            provided ??= ImmutableArray.CreateBuilder<ResolvedProvidedMarkupArgument>();
            provided.Add(new ResolvedProvidedMarkupArgument(argument.Name,
                parentPosition.HasValue ? ImmutableArray.Create(parentPosition.Value, argument.Position) :
                    ImmutableArray.Create(argument.Position), expression));
        }
    }

    private static string NormalizeRelativeSourceMarkup(string rawValue, MarkupExtensionInfo markup,
        BindingContext context, int line, int column)
    {
        foreach (var argument in markup.Arguments)
        {
            var isAncestorType = argument.IsNamed
                ? string.Equals(argument.Name, "AncestorType", StringComparison.OrdinalIgnoreCase)
                : argument.Position == 1;
            if (!isAncestorType)
                continue;
            var original = argument.RawValue ?? argument.Value;
            var normalized = NormalizeAncestorType(original, context, line, column);
            return normalized == original ? rawValue : RewriteMarkupArguments(rawValue, markup,
                new Dictionary<int, string> { [argument.Position] = normalized });
        }
        return rawValue;
    }

    private static string NormalizeResourceKeyMarkup(string rawValue, MarkupExtensionInfo markup,
        BindingContext context, int line, int column)
    {
        var key = markup.PositionalArguments.Length > 0 ? markup.PositionalArguments[0] :
            markup.NamedArguments.TryGetValue("ResourceKey", out var namedKey) ? namedKey : null;
        if (key is not null && WpfResourceKeySemantics.TryBindKnownKey(key, context, line, column, out var keyExpression))
        {
            var kind = WpfMarkupExtensionSemantics.Classify(markup.Name, context);
            var name = kind == XamlMarkupExtensionKind.DynamicResource ? "DynamicResource" : "StaticResource";
            return "{" + name + " " + WpfResourceKeySemantics.EncodeExpression(keyExpression) + "}";
        }
        if (key is not null && MarkupParser.TryParseMarkupExtension(key, out var keyMarkup) &&
            WpfMarkupExtensionSemantics.Classify(keyMarkup.Name, context) == XamlMarkupExtensionKind.Static &&
            TryBuildStaticMarkupExtensionQualified(keyMarkup, context, out var staticValue) &&
            Emission.CodeGenUtilities.TryUnquote(staticValue, out var normalizedStatic))
        {
            foreach (var argument in markup.Arguments)
            {
                if (markup.PositionalArguments.Length > 0 ? argument.IsNamed :
                    !argument.IsNamed || !string.Equals(argument.Name, "ResourceKey", StringComparison.OrdinalIgnoreCase))
                    continue;
                return normalizedStatic == (argument.RawValue ?? argument.Value) ? rawValue :
                    RewriteMarkupArguments(rawValue, markup,
                        new Dictionary<int, string> { [argument.Position] = normalizedStatic });
            }
        }
        return rawValue;
    }

    private static string NormalizeAncestorType(string rawValue, BindingContext context, int line, int column)
    {
        if (MarkupParser.TryParseMarkupExtension(rawValue, out var markup))
        {
            if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Type)
                return rawValue;
            if (TryNormalizeBindingTypeMarkupExtension(rawValue, markup, context, out var normalized))
                return normalized;
        }
        else if (TypeResolver.ResolveTypeToken(XamlQuotedValueSemantics.TrimAndUnquote(rawValue), context) is { } type)
            return "{x:Type " + CanonicalTypeToken(type) + "}";

        ReportUnresolvedType(context, rawValue, line, column);
        return rawValue;
    }

    private static string CanonicalTypeToken(ITypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions & ~SymbolDisplayMiscellaneousOptions.UseSpecialTypes));

    private static bool TryNormalizeBindingTypeMarkupExtension(
        string rawMarkup,
        MarkupExtensionInfo markupInfo,
        BindingContext context,
        out string normalizedMarkup)
    {
        normalizedMarkup = string.Empty;

        string? rawTypeToken = null;
        if (markupInfo.NamedArguments.TryGetValue("Type", out var namedTypeToken) ||
            markupInfo.NamedArguments.TryGetValue("TypeName", out namedTypeToken))
        {
            rawTypeToken = namedTypeToken;
        }
        else if (markupInfo.PositionalArguments.Length > 0)
        {
            rawTypeToken = markupInfo.PositionalArguments[0];
        }
        rawTypeToken ??= TryExtractRawTypeMarkupToken(rawMarkup);

        if (rawTypeToken is null)
        {
            return false;
        }

        var typeToken = XamlQuotedValueSemantics.TrimAndUnquote(rawTypeToken).Trim();
        if (typeToken.Length == 0)
        {
            return false;
        }

        var resolvedType = TypeResolver.ResolveTypeToken(typeToken, context);
        if (resolvedType is null)
        {
            return false;
        }

        normalizedMarkup = "{x:Type " + CanonicalTypeToken(resolvedType) + "}";
        return true;
    }

    private static string? TryExtractRawTypeMarkupToken(string rawMarkup)
    {
        var trimmed = rawMarkup.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}')
        {
            return null;
        }

        var inner = trimmed.Substring(1, trimmed.Length - 2).Trim();
        if (!inner.StartsWith("x:Type", StringComparison.Ordinal) &&
            !inner.StartsWith("Type", StringComparison.Ordinal))
        {
            return null;
        }

        var separatorIndex = inner.IndexOf(' ');
        if (separatorIndex < 0 || separatorIndex == inner.Length - 1)
        {
            return null;
        }

        var token = inner.Substring(separatorIndex + 1).Trim();
        if (token.StartsWith("Type=", StringComparison.Ordinal) ||
            token.StartsWith("TypeName=", StringComparison.Ordinal))
        {
            var equalsIndex = token.IndexOf('=');
            if (equalsIndex >= 0 && equalsIndex < token.Length - 1)
            {
                token = token.Substring(equalsIndex + 1).Trim();
            }
        }

        return token.Length == 0 ? null : token;
    }
}
