using System.ComponentModel;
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
