namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>One semantically verified replacement for a missing member in authored Native binding markup.</summary>
internal readonly record struct WpfNativePathCorrection(int Line, int Column, string OriginalValue,
    int SegmentIndex, string OldMember, string NewMember, bool IsPrefixCompletion);
