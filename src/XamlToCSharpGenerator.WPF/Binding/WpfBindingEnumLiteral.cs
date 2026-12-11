using System;
using System.Globalization;
using System.Linq;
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
        if (GetDefinedInt32Member(value, type) is { } memberName)
            return typeName + "." + CodeGenUtilities.EscapeIdentifier(memberName);
        context.Diagnostics.Add(new DiagnosticInfo("TX0202", option + " requires a defined " +
            (type?.Name ?? metadataName) + " value; cannot use '" + XamlQuotedValueSemantics.TrimAndUnquote(value) + "'.",
            context.Document.FilePath, line, column, true));
        // The owning diagnostic must not cascade into errors in generated C#.
        return "default(" + typeName + ")";
    }

    internal static string? GetDefinedInt32Member(string value, INamedTypeSymbol? type)
    {
        var literal = XamlQuotedValueSemantics.TrimAndUnquote(value).Trim();
        if (literal.StartsWith("{}", StringComparison.Ordinal)) literal = literal.Substring(2).Trim();
        if (type is not { TypeKind: TypeKind.Enum, EnumUnderlyingType.SpecialType: SpecialType.System_Int32 } ||
            !TryParse(literal, type, out var numeric)) return null;

        // EnumConverter parses case-insensitive names, signed decimals and comma ORs.
        // These WPF setters accept the enum's defined constants, not arbitrary integers.
        foreach (var member in type.GetMembers())
            if (member is IFieldSymbol { HasConstantValue: true, ConstantValue: int constant } && constant == unchecked((int)numeric))
                return member.Name;
        return null;
    }

    internal static bool CanConvert(string value, INamedTypeSymbol type) => TryParse(value, type, out _);

    private static bool TryParse(string value, INamedTypeSymbol type, out ulong result)
    {
        var bounds = type.EnumUnderlyingType?.SpecialType switch
        {
            SpecialType.System_SByte => ((decimal)sbyte.MinValue, (decimal)sbyte.MaxValue),
            SpecialType.System_Byte => (0m, (decimal)byte.MaxValue),
            SpecialType.System_Int16 => ((decimal)short.MinValue, (decimal)short.MaxValue),
            SpecialType.System_UInt16 => (0m, (decimal)ushort.MaxValue),
            SpecialType.System_Int32 => ((decimal)int.MinValue, (decimal)int.MaxValue),
            SpecialType.System_UInt32 => (0m, (decimal)uint.MaxValue),
            SpecialType.System_Int64 => ((decimal)long.MinValue, (decimal)long.MaxValue),
            SpecialType.System_UInt64 => (0m, (decimal)ulong.MaxValue),
            _ => (1m, 0m)
        };
        result = 0;
        foreach (var part in value.Split(','))
        {
            var token = part.Trim();
            if (!decimal.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                var field = type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(member =>
                    member.HasConstantValue && string.Equals(member.Name, token, StringComparison.OrdinalIgnoreCase));
                if (field?.ConstantValue is null) return false;
                number = Convert.ToDecimal(field.ConstantValue, CultureInfo.InvariantCulture);
            }
            if (number < bounds.Item1 || number > bounds.Item2) return false;
            result |= number < 0 ? unchecked((ulong)(long)number) : (ulong)number;
        }
        return true;
    }
}