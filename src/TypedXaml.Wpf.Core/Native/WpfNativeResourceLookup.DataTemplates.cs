using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeResourceLookup
{
    internal WpfNativeTemplateQuery? TemplateQuery { get; init; }

    internal XamlObjectNode? FindStableStaticResource(XamlObjectNode node, string key, XamlPropertyAssignment position,
        bool resolvingBasedOn = false)
    {
        var found = FindResource(node, key, context.Document, position,
            resolvingBasedOn ? TargetKind.BasedOn : TargetKind.Property, requestingSetterStyle: null);
        return found is { State: LookupState.Found, AssemblyName: null } && !ApplicationResourcesCanChange(found)
            ? found.Entry : null;
    }

    // Record during the existing attribute walk. No extra tree walk or collection per control.
    internal struct TemplateUses
    {
        internal XamlPropertyAssignment? Item, Content, Header, Cell, Editing;
        internal readonly bool Any => Item != null || Content != null || Header != null || Cell != null || Editing != null;

        internal void Record(XamlPropertyAssignment assignment)
        {
            switch (assignment.PropertyName)
            {
                case "ItemTemplate": Item = assignment; break;
                case "ContentTemplate": Content = assignment; break;
                case "HeaderTemplate": Header = assignment; break;
                case "CellTemplate": Cell = assignment; break;
                case "CellEditingTemplate": Editing = assignment; break;
            }
        }
    }

    // Run after binding all attributes. ItemTemplate can precede ItemsSource,
    // and the binder may need to resolve an indexed path before its type is known.
    internal void ValidateTemplateConsumer(XamlObjectNode node, INamedTypeSymbol? target, BindingContext scope,
        TemplateUses templates, INamedTypeSymbol? itemType, WpfCompiledBinding.BoundValueType? content,
        WpfCompiledBinding.BoundValueType? header, INamedTypeSymbol? rowType)
    {
        if (target is null || node.Condition is not null || node.FactoryMethod is not null ||
            // Detached columns cannot bind to DataContext, but their template receives the grid's row.
            (!scope.CompiledBindingsAllowed && rowType is null) || scope.Compilation is not CSharpCompilation compilation ||
            (context.Document.IsClassBacked && ReferenceEquals(node, context.Document.RootObject))) return;

        // Custom controls may override dependency property metadata or redirect the data.
        bool Stock(string name) =>
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", name, compilation, out var stock) &&
            stock is not null && SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, stock.ContainingAssembly) &&
            TypeMemberFinder.IsSameOrDerivedFrom(target, stock);

        if (templates.Item is { } itemTemplate && itemType is not null && Stock("ItemsControl") &&
            !WpfNativeItemsSourceType.HasHierarchicalContainers(target, scope))
            Check(itemTemplate, itemType, "ItemsSource");

        if (templates.Content is { } body && (Stock("ContentControl") || Stock("ContentPresenter")))
            CheckProperty(body, content, "Content");
        if (templates.Header is { } title && (Stock("HeaderedContentControl") || Stock("HeaderedItemsControl")))
            CheckProperty(title, header, "Header");

        if (rowType != null && (templates.Cell != null || templates.Editing != null) &&
            (WpfDataGridRowType.IsStockTemplateColumn(target, scope) || Stock("GridViewColumn")) &&
            (node.DataType is null ? rowType : scope.DataType) is { } row)
        {
            if (templates.Cell is { } cell) Check(cell, row, "the row");
            if (templates.Editing is { } editing) Check(editing, row, "the row");
        }

        void CheckProperty(XamlPropertyAssignment assignment, WpfCompiledBinding.BoundValueType? value, string property)
        {
            if (value is { } bound)
            {
                if (WpfValidationTargetTypes.TryMap(bound.Type, bound.Compilation, compilation, out var mapped))
                    Check(assignment, mapped, property);
            }
            else if (WpfNativeItemsSourceType.InferStockContent(node, scope, property) is { } stock)
                Check(assignment, stock, property);
        }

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
        bool MayRedirect(XamlPropertyAssignment assignment) => assignment == templates.Item &&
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
