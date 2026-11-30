using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.MiniLanguageParsing.Text;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Resolve property-specific literal converters before falling back to the property's declared type.</summary>
internal static class WpfPropertyLiteralConverter
{
    public static bool TryConvert(string text, IPropertySymbol property, BindingContext context, int line, int column, out string expression, bool unescapeAttribute = true, ITypeSymbol? resultType = null)
    {
        expression = string.Empty;
        if (context.Compilation.Language != LanguageNames.CSharp) return false;
        AttributeData? attribute = null;
        for (var current = property; current is not null && attribute is null; current = current.OverriddenProperty)
            attribute = current.GetAttributes().FirstOrDefault(candidate => candidate.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute");
        if (attribute is null || attribute.ConstructorArguments.Length != 1) return false;
        var argument = attribute.ConstructorArguments[0].Value;
        var converter = argument as INamedTypeSymbol;
        var converterName = argument as string;
        if (converter is null && !string.IsNullOrWhiteSpace(converterName))
        {
            // Reuse balanced splitting; commas inside generic type names are not assembly separators.
            var parts = TopLevelTextParser.SplitTopLevel(converterName!, ',', trimTokens: true);
            var metadataName = parts[0];
            if (metadataName.StartsWith("global::", StringComparison.Ordinal)) metadataName = metadataName.Substring(8);
            if (parts.Length > 1)
            {
                var assembly = XmlnsDefinitionCache.EnumerateAssemblies(context.Compilation)
                    .FirstOrDefault(candidate => string.Equals(candidate.Name, parts[1], StringComparison.OrdinalIgnoreCase));
                converter = assembly?.GetTypeByMetadataName(metadataName) ?? assembly?.ResolveForwardedType(metadataName);
            }
            else converter = context.Compilation.GetTypeByMetadataName(metadataName);
        }
        if (converter is null && string.IsNullOrWhiteSpace(converterName)) return false;
        // Existing WPF adapters supply the owning target/ambient scope required by these converters.
        // Do not replace those paths with a context-free ConvertFromInvariantString call.
        if (converter?.ToDisplayString() is "System.Windows.Input.CommandConverter" or
            "System.Windows.Markup.DependencyPropertyConverter" or "System.Windows.Markup.RoutedEventConverter" or
            "System.Windows.PropertyPathConverter" or "System.Windows.Markup.TypeTypeConverter" or
            "System.Windows.Markup.SetterTriggerConditionValueConverter" or "System.Windows.Markup.EventSetterHandlerConverter") return false;
        var caller = (ISymbol?)(context.Document.ClassFullName is { } className ? context.Compilation.GetTypeByMetadataName(className) : null)
            ?? context.Compilation.Assembly;
        var converterBase = context.Compilation.GetTypeByMetadataName("System.ComponentModel.TypeConverter");
        if (converter is null || converterBase is null || converter.IsAbstract || converter.IsUnboundGenericType ||
            !TypeMemberFinder.IsSameOrDerivedFrom(converter, converterBase) ||
            !context.Compilation.IsSymbolAccessibleWithin(converter, caller) ||
            !converter.InstanceConstructors.Any(constructor => constructor.Parameters.Length == 0 && context.Compilation.IsSymbolAccessibleWithin(constructor, caller)))
        {
            context.Diagnostics.Add(new DiagnosticInfo("WXSG0212", "Property '" + property.Name +
                "' requires an accessible TypeConverter with a parameterless constructor: '" + (converter?.ToDisplayString() ?? converterName) + "'.",
                context.Document.FilePath, line, column, true));
            expression = "default(" + (resultType ?? property.Type).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")";
            return true;
        }
        var literal = unescapeAttribute && text.StartsWith("{}", StringComparison.Ordinal) ? text.Substring(2) : text;
        expression = "(" + (resultType ?? property.Type).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")new " +
            converter.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "().ConvertFromInvariantString(" +
            CodeGenUtilities.EscapeStringLiteral(literal) + ")";
        // The explicit constructor makes converter selection compile-time checked and avoids runtime member lookup.
        return true;
    }
}
