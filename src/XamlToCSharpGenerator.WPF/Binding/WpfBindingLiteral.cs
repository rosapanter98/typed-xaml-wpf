using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>An authored string or x:Null for WPF to convert against the actual target.</summary>
internal readonly record struct WpfBindingLiteral(string? Value)
{
    internal string Expression => Value is null ? "null" : CodeGenUtilities.EscapeStringLiteral(Value);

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
            SpecialType.System_DateTime when Regex.IsMatch(Value.Trim(), @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z") =>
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

        // WPF converts replacements using invariant double.Parse. The DP validates the
        // result, so negative lengths and nonfinite values must reach the target intact.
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
            return Regex.IsMatch(component, @"\A[+-]?(?:NaN|Infinity)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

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
