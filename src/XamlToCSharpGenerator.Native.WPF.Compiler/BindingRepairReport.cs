namespace XamlToCSharpGenerator.Native.WPF.Compiler;

// Private compiler -> CLI protocol. An explicit tool request runs in a fresh scratch
// directory, including when a binding error stops the build before C# analyzers run.
internal sealed record BindingRepairReport(int Version, string Project, string Framework, List<BindingRepairPage> Pages);
internal sealed record BindingRepairPage(string File, string SourceHash, List<BindingRepair> Edits);
internal sealed record BindingRepair(string DiagnosticId, int Line, int Column, int Start, string OldText, string NewText);
