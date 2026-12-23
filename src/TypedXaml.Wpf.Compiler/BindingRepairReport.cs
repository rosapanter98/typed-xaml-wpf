namespace TypedXaml.Wpf.Compiler;

// Private compiler -> CLI protocol. An explicit tool request runs in a fresh scratch
// directory, including when a binding error stops the build before C# analyzers run.
internal sealed record BindingRepairReport(int Version, string Project, string Framework, List<BindingRepairPage> Pages);
internal sealed record BindingRepairPage(string File, string SourceHash, List<BindingRepair> Edits,
    List<BindingDecision>? Decisions = null);
internal sealed record BindingDecision(string Message, int Line, int Column, int EndLine, int EndColumn,
    string? Engine = null, string? ReasonCode = null, string? Suggestion = null);
internal sealed record BindingRepair(string DiagnosticId, int Line, int Column, int Start, string OldText, string NewText);
