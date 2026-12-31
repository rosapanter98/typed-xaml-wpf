using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace TypedXaml.Wpf.Compiler;

internal sealed class ProjectAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
{
    private readonly AnalyzerConfigSet configs;
    // Both configuration passes and peer generators query the same path snapshot.
    // This provider lives for one manifest, including when a worker is reused.
    private readonly ConcurrentDictionary<string, AnalyzerConfigOptions> byPath = new(StringComparer.Ordinal);

    internal ProjectAnalyzerConfigOptionsProvider(CompilationManifest manifest, NativeCSharpSourceParser.WorkerCache? worker)
    {
        // Read and verify every snapshot even on a cache hit. Paths and order affect
        // sections and precedence, and each invocation still owns its path lookups.
        var verified = manifest.AnalyzerConfigs.Select(item => (item.Path, item.ReadInputText())).ToImmutableArray();
        configs = NativeCSharpSourceParser.ParseConfigs(verified, worker);
        GlobalOptions = new DictionaryOptions(configs.GlobalConfigOptions.AnalyzerOptions);
        SyntaxTreeOptions = new TreeOptions(configs);
    }

    public override AnalyzerConfigOptions GlobalOptions { get; }
    internal SyntaxTreeOptionsProvider SyntaxTreeOptions { get; }
    internal ImmutableArray<Diagnostic> Diagnostics => configs.GlobalConfigOptions.Diagnostics;
    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => ForPath(tree.FilePath);
    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => ForPath(textFile.Path);

    private AnalyzerConfigOptions ForPath(string path)
        => byPath.GetOrAdd(path, static (file, set) => new DictionaryOptions(set.GetOptionsForSourcePath(file).AnalyzerOptions), configs);

    private sealed class TreeOptions(AnalyzerConfigSet configs) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = configs.GetOptionsForSourcePath(tree.FilePath).AnalyzerOptions;
            return values.TryGetValue("generated_code", out var text) && bool.TryParse(text, out var generated)
                ? generated ? GeneratedKind.MarkedGenerated : GeneratedKind.NotGenerated : GeneratedKind.Unknown;
        }

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId,
            CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return configs.GetOptionsForSourcePath(tree.FilePath).TreeOptions.TryGetValue(diagnosticId, out severity);
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId,
            CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return configs.GlobalConfigOptions.TreeOptions.TryGetValue(diagnosticId, out severity);
        }
    }

    private sealed class DictionaryOptions(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override IEnumerable<string> Keys => values.Keys;
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}

internal sealed class ProjectAdditionalText : AdditionalText
{
    private readonly SourceText text;
    internal ProjectAdditionalText(string path, string content)
    {
        Path = path;
        text = SourceText.From(content, Encoding.UTF8);
    }
    public override string Path { get; }
    public override SourceText GetText(CancellationToken cancellationToken = default) { cancellationToken.ThrowIfCancellationRequested(); return text; }
}
