using System;
using System.Globalization;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Bind the Int32-backed WPF binding enums using reference symbols, not runtime type lookup.</summary>
internal static class WpfBindingEnumLiteral
{
    internal static string Bind(string value, string metadataName, string option,
        BindingContext context, int line, int column)
    {
        var type = context.Compilation.GetTypeByMetadataName(metadataName);
        var typeName = type?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "global::" + metadataName;
        var literal = XamlQuotedValueSemantics.TrimAndUnquote(value).Trim();
        if (literal.StartsWith("{}", StringComparison.Ordinal)) literal = literal.Substring(2).Trim();
        if (type is { TypeKind: TypeKind.Enum, EnumUnderlyingType.SpecialType: SpecialType.System_Int32 } &&
            TryParse(literal, type, out var numeric))
        {
            // EnumConverter parses case-insensitive names, signed decimals and comma ORs.
            // These WPF setters accept the enum's defined constants, not arbitrary integers.
            foreach (var member in type.GetMembers())
                if (member is IFieldSymbol { HasConstantValue: true, ConstantValue: int constant } && constant == numeric)
                    return typeName + "." + CodeGenUtilities.EscapeIdentifier(member.Name);
        }
        context.Diagnostics.Add(new DiagnosticInfo("WXSG0202", option + " requires a defined " +
            (type?.Name ?? metadataName) + " value; cannot use '" + XamlQuotedValueSemantics.TrimAndUnquote(value) + "'.",
            context.Document.FilePath, line, column, true));
        // The owning diagnostic must not cascade into errors in generated C#.
        return "default(" + typeName + ")";
    }

    private static bool TryParse(string value, INamedTypeSymbol type, out int result)
    {
        result = 0;
        foreach (var part in value.Split(','))
        {
            var token = part.Trim();
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            { result |= number; continue; }
            var found = false;
            foreach (var member in type.GetMembers())
                if (member is IFieldSymbol { HasConstantValue: true, ConstantValue: int constant } &&
                    string.Equals(member.Name, token, StringComparison.OrdinalIgnoreCase))
                { result |= constant; found = true; break; }
            if (!found) return false;
        }
        return true;
    }
}
