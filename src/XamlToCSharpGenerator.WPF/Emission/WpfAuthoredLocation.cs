using System;
using System.Globalization;

namespace XamlToCSharpGenerator.WPF.Emission;

internal readonly record struct WpfAuthoredLocation(string FilePath, int Line, int Column)
{
    private static readonly char[] UnsupportedDirectiveCharacters = { '"', '\0', '\r', '\n', '\u0085', '\u2028', '\u2029' };

    private string LineNumber => Math.Max(1, Line).ToString(CultureInfo.InvariantCulture);

    internal string LineDirective => "#line " + LineNumber +
        (FilePath.Length != 0 && FilePath.IndexOfAny(UnsupportedDirectiveCharacters) < 0 ? " \"" + FilePath + "\"" : "");

    internal string TraceLiteral => CodeGenUtilities.EscapeStringLiteral(FilePath + "(" + LineNumber + "," +
        Math.Max(1, Column).ToString(CultureInfo.InvariantCulture) + ")");
}
