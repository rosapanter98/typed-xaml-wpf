using System.Linq;
using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfVisibilityBinding
{
    internal const string ConverterInitializer = "Converter = new global::System.Windows.Controls.BooleanToVisibilityConverter()";

    internal static bool HasConverter(Compilation compilation)
    {
        const string name = "System.Windows.Controls.BooleanToVisibilityConverter";
        return WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var element) &&
            element?.ContainingAssembly.GetTypeByMetadataName(name) is { } converter &&
            SymbolEqualityComparer.Default.Equals(converter, compilation.GetTypeByMetadataName(name));
    }

    internal static ITypeSymbol? ResolveType(Compilation compilation) =>
        WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", compilation, out var owner) && owner is not null
            ? owner.GetMembers("Visibility").OfType<IPropertySymbol>().SingleOrDefault()?.Type
            : null;
}
