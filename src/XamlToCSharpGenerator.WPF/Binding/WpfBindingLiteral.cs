using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>An authored string or x:Null for WPF to convert against the actual target.</summary>
internal readonly record struct WpfBindingLiteral(string? Value)
{
    internal string Expression => Value is null ? "null" : CodeGenUtilities.EscapeStringLiteral(Value);

    internal static string ReadMarkupText(MarkupExtensionArgument argument)
    {
        // The parser preserves delimiters in Value but has already decoded escaped quotes.
        return XamlQuotedValueSemantics.IsWrapped(argument.RawValue ?? argument.Value)
            ? XamlQuotedValueSemantics.UnquoteWrapped(argument.Value)
            : argument.Value;
    }

    internal string? Validate(string option, ITypeSymbol? targetType, Compilation compilation)
    {
        if (targetType is null) return null;

        var nullable = targetType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        if (Value is null) return targetType.IsValueType && !nullable ? Invalid() : null;
        if (nullable)
        {
            if (Value.Length == 0) return null;
            targetType = ((INamedTypeSymbol)targetType).TypeArguments[0];
        }

        if (targetType is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType &&
            !enumType.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() is
                "System.ComponentModel.TypeConverterAttribute" or "System.ComponentModel.TypeDescriptionProviderAttribute"))
            return WpfBindingEnumLiteral.CanConvert(Value, enumType) ? null : Invalid();

        if (targetType.Name is "Brush" or "Color" &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Media", targetType.Name, compilation, out var mediaType) &&
            SymbolEqualityComparer.Default.Equals(targetType, mediaType))
            return CanConvertColor(Value, targetType.ContainingAssembly) ? null : Invalid();

        if (targetType.Name is "Thickness" or "CornerRadius" or "GridLength" &&
            WpfKnownTypeResolver.TryResolve("System.Windows", targetType.Name, compilation, out var layoutType) &&
            SymbolEqualityComparer.Default.Equals(targetType, layoutType))
        {
            if (targetType.Name == "GridLength") return CanConvertGridLength(Value) ? null : Invalid();

            var thickness = targetType.Name == "Thickness";
            var components = Regex.Split(Value.Trim(), @"\s*,\s*|\s+");
            var validCount = components.Length is 1 or 4 || (thickness && components.Length == 2);
            return validCount && components.All(component => CanConvertLayoutComponent(component, thickness)) ? null : Invalid();
        }

        // These converters have fixed BCL behavior. Leave application and framework-specific
        // converters, custom DP validators and runtime-shaped values to WPF.
        var converter = targetType.SpecialType switch
        {
            SpecialType.System_Boolean => (TypeConverter)new BooleanConverter(),
            SpecialType.System_Char => new CharConverter(),
            SpecialType.System_Byte => new ByteConverter(),
            SpecialType.System_SByte => new SByteConverter(),
            SpecialType.System_Int16 => new Int16Converter(),
            SpecialType.System_UInt16 => new UInt16Converter(),
            SpecialType.System_Int32 => new Int32Converter(),
            SpecialType.System_UInt32 => new UInt32Converter(),
            SpecialType.System_Int64 => new Int64Converter(),
            SpecialType.System_UInt64 => new UInt64Converter(),
            SpecialType.System_Single => new SingleConverter(),
            SpecialType.System_Double => new DoubleConverter(),
            SpecialType.System_Decimal => new DecimalConverter(),
            // WPF converts replacements with invariant culture. A date without a year
            // can change validity between compilation and use (for example, February 29).
            SpecialType.System_DateTime when IsoDatePattern.IsMatch(Value.Trim()) =>
                new DateTimeConverter(),
            _ when IsCoreType("Guid") => new GuidConverter(),
            _ when IsCoreType("TimeSpan") => new TimeSpanConverter(),
            _ => null
        };
        if (converter is null) return null;
        try
        {
            converter.ConvertFromInvariantString(Value);
            return null;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or NotSupportedException)
        {
            if (targetType.SpecialType is SpecialType.System_Single or SpecialType.System_Double)
            {
                // .NET Framework rejects floating-point overflow where modern .NET yields infinity.
                // The compiler host and the WPF application can use different runtimes.
                for (Exception? cause = error; cause is not null; cause = cause.InnerException)
                    if (cause is OverflowException) return null;
            }
            return Invalid();
        }

        bool IsCoreType(string name) => targetType.Name == name && SymbolEqualityComparer.Default.Equals(targetType,
            compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly.GetTypeByMetadataName("System." + name));

        string Invalid() => option + " cannot be converted to target property type '" + targetType.ToDisplayString() + "'.";
    }

    private static bool CanConvertColor(string value, IAssemblySymbol presentationCore)
    {
        var color = value.Trim();
        if (color.StartsWith("#", StringComparison.Ordinal))
            return color.Length is 4 or 5 or 7 or 9 && color.Skip(1).All(Uri.IsHexDigit);
        if (color.StartsWith("sc#", StringComparison.Ordinal))
        {
            var components = Regex.Split(color.Substring(3).Trim(), @"\s*,\s*|\s+");
            return components.Length is 3 or 4 && components.All(CanParseFloatingPoint);
        }
        // ICC profile availability and channel count are resolved by WPF at runtime.
        if (color.StartsWith("ContextColor ", StringComparison.OrdinalIgnoreCase)) return true;

        // WPF uppercases input with the invariant culture before matching its ASCII color names.
        var name = color.ToUpperInvariant();
        var colors = presentationCore.GetTypeByMetadataName("System.Windows.Media.Colors");
        return colors is null || colors.GetMembers().OfType<IPropertySymbol>().Any(property =>
            property.IsStatic && property.DeclaredAccessibility == Accessibility.Public &&
            string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static bool CanConvertGridLength(string value)
    {
        var number = value.Trim();
        if (number.Equals("Auto", StringComparison.OrdinalIgnoreCase) || number == "*") return true;

        // GridLengthConverter delegates to XamlGridLengthSerializer.FromString, then
        // constructs a GridLength. Its value must be finite after scaling to pixels.
        var factor = 1d;
        if (number.EndsWith("*", StringComparison.Ordinal))
            number = number.Substring(0, number.Length - 1);
        else
            TryStripPixelUnit(ref number, out factor);

        try
        {
            var length = double.Parse(number, CultureInfo.InvariantCulture) * factor;
            return !double.IsNaN(length) && !double.IsInfinity(length);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            // .NET Framework can overflow while parsing a value that rounds to a
            // finite double on modern .NET. Leave that boundary to the target runtime.
            return true;
        }
    }

    private static bool TryStripPixelUnit(ref string value, out double factor)
    {
        factor = 1d;
        if (value.Length < 2) return false;
        switch (value.Substring(value.Length - 2).ToLowerInvariant())
        {
            case "px": break;
            case "in": factor = 96d; break;
            case "cm": factor = 96d / 2.54d; break;
            case "pt": factor = 96d / 72d; break;
            default: return false;
        }
        value = value.Substring(0, value.Length - 2);
        return true;
    }

    private static bool CanConvertLayoutComponent(string component, bool thickness)
    {
        if (thickness)
        {
            if (component.Equals("Auto", StringComparison.OrdinalIgnoreCase)) return true;
            // Newer WPF versions convert a bare thickness unit to zero.
            if (TryStripPixelUnit(ref component, out _) && component.Length == 0) return true;
        }

        return CanParseFloatingPoint(component);
    }

    private static bool CanParseFloatingPoint(string component)
    {
        // WPF uses invariant numeric components. Range and finiteness depend on the target.
        try
        {
            _ = double.Parse(component, CultureInfo.InvariantCulture);
            return true;
        }
        catch (OverflowException)
        {
            // Modern .NET can return infinity for numbers that overflow on .NET Framework.
            return true;
        }
        catch (FormatException)
        {
            // Older hosts reject some spellings of the IEEE values accepted by modern .NET.
            return IeeeSpecialNumberPattern.IsMatch(component);
        }
    }

    private static readonly Regex IsoDatePattern =
        new(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IeeeSpecialNumberPattern =
        new(@"\A[+-]?(?:NaN|Infinity)\z", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static ITypeSymbol? ResolveTargetType(INamedTypeSymbol owner, string propertyName, BindingContext context)
    {
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var members = type.GetMembers(propertyName + "Property");
            if (members.IsEmpty) continue;
            var field = members.OfType<IFieldSymbol>().FirstOrDefault(candidate => candidate.IsStatic &&
                candidate.DeclaredAccessibility == Accessibility.Public);
            return field is not null && WpfDependencyPropertyRegistrationResolver.TryResolve(field, context, out var registration, out _) &&
                registration.Name == propertyName && registration.OwnerTypes.Any(registered => TypeMemberFinder.IsSameOrDerivedFrom(owner, registered))
                ? registration.ValueType : null;
        }
        return null;
    }
}
