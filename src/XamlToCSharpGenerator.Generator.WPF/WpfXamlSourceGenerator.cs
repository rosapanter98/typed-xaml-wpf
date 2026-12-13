using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.Generator.WPF;

/// <summary>Supplies Native editor declarations and configuration diagnostics. WPF builds the views.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class WpfXamlSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        WpfNativeDesignTimeSupport.Initialize(context);
}
