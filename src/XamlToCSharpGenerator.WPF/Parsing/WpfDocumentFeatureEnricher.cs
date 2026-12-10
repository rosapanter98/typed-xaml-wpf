using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Models;

namespace XamlToCSharpGenerator.WPF.Parsing;

public sealed class WpfDocumentFeatureEnricher : IXamlDocumentEnricher
{
    private static readonly XNamespace Xaml2006 = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly MarkupExpressionParser MarkupParser = new();

    public static WpfDocumentFeatureEnricher Instance { get; } = new(honorPrecompileOptOut: true);
    internal static WpfDocumentFeatureEnricher NativeInstance { get; } = new(honorPrecompileOptOut: false);
    private readonly bool honorPrecompileOptOut;

    private WpfDocumentFeatureEnricher(bool honorPrecompileOptOut)
    {
        this.honorPrecompileOptOut = honorPrecompileOptOut;
    }

    public (XamlDocumentModel Document, ImmutableArray<DiagnosticInfo> Diagnostics) Enrich(
        XamlDocumentModel document,
        XamlDocumentParseContext parseContext)
    {
        var codeBlocks = ImmutableArray.CreateBuilder<WxsgCodeBlock>();
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var checkRetiredNamespace = !honorPrecompileOptOut || document.Precompile != false;
        var hasImplicitRetiredNamespace = document.XmlNamespaces.Values.Contains(WpfXmlNamespaces.RetiredTypedXaml);

        foreach (var element in parseContext.RootElement.DescendantsAndSelf())
        {
            if (ShouldIgnoreElement(element, parseContext.IgnoredNamespaces))
            {
                continue;
            }

            if (checkRetiredNamespace && FindRetiredNamespace(element, document.XmlNamespaces, hasImplicitRetiredNamespace) is { } origin &&
                !element.Ancestors().Any(ancestor => ShouldIgnoreElement(ancestor, parseContext.IgnoredNamespaces)))
            {
                var location = (IXmlLineInfo)origin;
                diagnostics.Add(new DiagnosticInfo("TX0229",
                    "Replace the retired XAML namespace 'urn:wxsg' with 'urn:typed-xaml'. Specify Mode=OneWay to retain the old binding default.",
                    document.FilePath, location.HasLineInfo() ? location.LineNumber : 1,
                    location.HasLineInfo() ? location.LinePosition : 1, true));
                checkRetiredNamespace = false;
            }

            AddElementFeatures(element, parseContext.ConditionalNamespacesByRawUri, codeBlocks, diagnostics, document);
        }

        // The upstream engine's XamlDocumentModel carries no x:Code state, so the blocks
        // travel through CodeBlockRegistry keyed by this exact model instance - which is
        // the same instance the binders and emitters receive downstream (no clones of the
        // model are made between enrichment and emission).
        CodeBlockRegistry.Set(document, codeBlocks.ToImmutable());

        return (document, diagnostics.ToImmutable());
    }

    private static void AddElementFeatures(
        XElement element,
        ImmutableDictionary<string, ConditionalXamlExpression> conditionalNamespacesByRawUri,
        ImmutableArray<WxsgCodeBlock>.Builder codeBlocks,
        ImmutableArray<DiagnosticInfo>.Builder diagnostics,
        XamlDocumentModel document)
    {
        if (!IsCodeElement(element))
        {
            return;
        }

        var lineInfo = (IXmlLineInfo)element;
        var line = lineInfo.HasLineInfo() ? lineInfo.LineNumber : 1;
        var column = lineInfo.HasLineInfo() ? lineInfo.LinePosition : 1;

        if (!document.IsClassBacked)
        {
            diagnostics.Add(new DiagnosticInfo(
                "TX0001",
                "x:Code requires x:Class-backed root element.",
                document.FilePath,
                line,
                column,
                false));
            return;
        }

        var rawCode = element.Value;
        var condition = XamlConditionalNamespaceUtilities.TryGetConditionalExpression(
            element.Name.NamespaceName,
            conditionalNamespacesByRawUri);

        codeBlocks.Add(new WxsgCodeBlock(
            RawCode: rawCode,
            Line: line,
            Column: column,
            Condition: condition));
    }

    private static XObject? FindRetiredNamespace(XElement element, ImmutableDictionary<string, string> namespaces,
        bool hasImplicitRetiredNamespace)
    {
        foreach (var attribute in element.Attributes())
            if (attribute.IsNamespaceDeclaration && IsRetiredNamespace(attribute.Value))
                return attribute;

        if (!hasImplicitRetiredNamespace) return null;
        // XmlnsPrefix can supply a namespace without an authored xmlns declaration.
        if (IsRetiredNamespace(element.Name.NamespaceName)) return element;
        foreach (var attribute in element.Attributes())
            if (IsRetiredNamespace(attribute.Name.NamespaceName) ||
                (!attribute.IsNamespaceDeclaration && UsesRetiredMarkup(attribute.Value, element, namespaces)))
                return attribute;
        return null;
    }

    private static bool IsRetiredNamespace(string namespaceName) =>
        namespaceName.StartsWith(WpfXmlNamespaces.RetiredTypedXaml, StringComparison.Ordinal) &&
        XamlConditionalNamespaceUtilities.NormalizeXmlNamespace(namespaceName) == WpfXmlNamespaces.RetiredTypedXaml;

    private static bool UsesRetiredMarkup(string value, XElement element, ImmutableDictionary<string, string> namespaces)
    {
        if (!MarkupParser.TryParseMarkupExtension(value.Trim(), out var root)) return false;
        var pending = new Stack<MarkupExtensionInfo>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var markup = pending.Pop();
            if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out _) &&
                namespaces.TryGetValue(prefix, out var xmlNamespace) && xmlNamespace == WpfXmlNamespaces.RetiredTypedXaml &&
                IsRetiredNamespace(element.GetNamespaceOfPrefix(prefix)?.NamespaceName ?? xmlNamespace))
                return true;

            foreach (var argument in markup.Arguments)
                if (MarkupParser.TryParseMarkupExtension(argument.RawValue ?? argument.Value, out var nested))
                    pending.Push(nested);
        }
        return false;
    }

    private static bool IsCodeElement(XElement element)
    {
        return element.Name.LocalName == "Code" &&
               element.Name.NamespaceName == Xaml2006.NamespaceName;
    }

    private static bool ShouldIgnoreElement(XElement element, ImmutableHashSet<string> ignoredNamespaces)
    {
        return ignoredNamespaces.Contains(element.Name.NamespaceName);
    }
}
