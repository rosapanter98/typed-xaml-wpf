using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed partial class WpfNativeResourceLookup
{
    internal WpfNativeTemplateQuery? TemplateQuery { get; init; }

    internal XamlObjectNode? FindStableStaticResource(XamlObjectNode node, string key, XamlPropertyAssignment position)
    {
        var found = FindResource(node, key, context.Document, position, TargetKind.Property, requestingSetterStyle: null);
        return found is { State: LookupState.Found, AssemblyName: null } && !ApplicationResourcesCanChange(found)
            ? found.Entry : null;
    }

    // Run after binding all attributes. ItemTemplate can precede ItemsSource,
    // and the binder may need to resolve an indexed path before its type is known.
    internal void ValidateTemplateConsumer(XamlObjectNode node, INamedTypeSymbol? target, BindingContext scope,
        XamlPropertyAssignment? itemTemplate, INamedTypeSymbol? itemType, XamlPropertyAssignment? contentTemplate,
        WpfCompiledBinding.BoundValueType? content)
    {
        if (target is null || node.Condition is not null || node.FactoryMethod is not null ||
            !scope.CompiledBindingsAllowed || scope.Compilation is not CSharpCompilation compilation ||
            (context.Document.IsClassBacked && ReferenceEquals(node, context.Document.RootObject))) return;

        // Custom controls may override dependency property metadata or redirect the data.
        bool Stock(string name) =>
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", name, compilation, out var stock) &&
            stock is not null && SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, stock.ContainingAssembly) &&
            TypeMemberFinder.IsSameOrDerivedFrom(target, stock);

        if (itemTemplate is not null && itemType is not null && Stock("ItemsControl") &&
            !WpfNativeItemsSourceType.HasHierarchicalContainers(target, scope))
            Check(itemTemplate, itemType, "ItemsSource");

        if (contentTemplate is null || !(Stock("ContentControl") || Stock("ContentPresenter"))) return;
        if (content is { } bound)
        {
            if (WpfValidationTargetTypes.TryMap(bound.Type, bound.Compilation, compilation, out var mapped))
                Check(contentTemplate, mapped, "Content");
        }
        else if (WpfNativeItemsSourceType.InferStockContent(node, scope) is { } value)
            Check(contentTemplate, value, "Content");

        void Check(XamlPropertyAssignment assignment, ITypeSymbol actual, string source)
        {
            if (actual is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                actual = nullable.TypeArguments[0];
            if (WpfBindingPathValidator.IsRuntimeShaped(actual) || actual.TypeKind == TypeKind.Error) return;
            var raw = assignment.Value.Trim();
            if (!parser.TryParseMarkupExtension(raw, out var markup) || markup.Arguments.Length != 1) return;
            var argument = markup.Arguments[0];
            var typed = IsResourceHead(raw, scope);
            if (!typed && WpfMarkupExtensionSemantics.Classify(markup.Name, scope) != XamlMarkupExtensionKind.StaticResource ||
                argument.IsNamed && argument.Name != (typed ? "Key" : "ResourceKey")) return;
            var token = (argument.RawValue ?? argument.Value).Trim();
            if (ReadLiteralKey(XamlQuotedValueSemantics.TrimAndUnquote(token)) is not { Length: > 0 } key) return;

            if (TemplateQuery is { } query && query.TrySelect(assignment, token, out var span))
            {
                if (MayRedirect(assignment)) return;
                query.Record(this, node, assignment, context.Document, documents, key, span, actual, compilation);
            }

            var found = FindResource(node, key, context.Document, assignment, TargetKind.Property, requestingSetterStyle: null);
            if (found is not { State: LookupState.Found, AssemblyName: null, Entry: { FactoryMethod: null } template } ||
                TemplateModel(template) is not { } expected) return;

            // WPF passes the original boxed object. A runtime subtype can satisfy
            // an explicit reference cast, but numeric and user-defined conversions do not run.
            var conversion = compilation.ClassifyConversion(actual, expected);
            if (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsUnboxing ||
                ApplicationResourcesCanChange(found)) return;

            if (MayRedirect(assignment)) return;

            var diagnostic = new DiagnosticInfo("TX0234",
                assignment.PropertyName + " '" + key + "' requires '" + expected.ToDisplayString() +
                "' but " + source + " supplies '" + actual.ToDisplayString() + "'.",
                context.Document.FilePath, assignment.Line, assignment.Column, true);
            scope.Diagnostics.Add(diagnostic);
            RecordLiteralKey?.Invoke(diagnostic, assignment, token);
        }

        // A list's implicit style can supply ItemContainerStyle, which changes the
        // content WPF passes to the selected template. Require the same proof for fixes.
        bool MayRedirect(XamlPropertyAssignment assignment) => assignment == itemTemplate &&
            (WpfNativeItemsSourceType.MayRedirectItemTemplate(node, target, scope, this, requireKnownStyle: true) ||
             FindResource(node, new LookupKey(null, target), context.Document, assignment,
                 TargetKind.Style, requestingSetterStyle: null).State == LookupState.Found);
    }

    internal INamedTypeSymbol? TemplateModel(XamlObjectNode template)
    {
        if (template.FactoryMethod is not null || ResolveType(template) is not { } type || !IsWpfType(type, "DataTemplate"))
            return null;

        // Resolve the declaration with the dictionary's prefixes, never the caller's.
        var declaration = context.WithXmlNamespaces(template.XmlNamespaces);
        var expected = template.DataType is { Length: > 0 } annotation
            ? TypeResolver.ResolveTypeToken(annotation, declaration) as INamedTypeSymbol
            : WpfNativeTemplateSourceType.Infer(template, type, declaration);
        return expected is { TypeKind: not TypeKind.Error } ? expected : null;
    }
}
