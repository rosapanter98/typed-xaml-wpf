using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace NativePeerDiagnosticAnalyzer;

[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class ProbeLabelAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = new(
        "PEER0001", "Authored peer probe", "The diagnostic-only analyzer found the authored ProbeLabel",
        "Test", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(static analysis =>
        {
            if (analysis.Symbol.Name != "ProbeLabel") return;

            var location = analysis.Symbol.Locations.FirstOrDefault(static candidate => candidate.IsInSource);
            if (location is not null)
                analysis.ReportDiagnostic(Diagnostic.Create(Rule, location));
        }, SymbolKind.NamedType);
    }
}
