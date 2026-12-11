using System;

namespace XamlToCSharpGenerator.WPF.Binding;

internal sealed class WpfPropertySpelling(string misspelling)
{
    private int bestDistance = 2;
    internal string? Best { get; private set; }
    internal bool IsAmbiguous { get; private set; }

    internal void Consider(string candidate)
    {
        var distance = string.Equals(misspelling, candidate, StringComparison.OrdinalIgnoreCase) ? 0 :
            IsSingleEdit(misspelling, candidate) ? 1 : 2;
        if (distance < bestDistance)
        {
            Best = candidate;
            bestDistance = distance;
            IsAmbiguous = false;
        }
        else if (distance == bestDistance && Best is not null && Best != candidate)
            IsAmbiguous = true;
    }

    private static bool IsSingleEdit(string shorter, string longer)
    {
        if (shorter.Length > longer.Length) (shorter, longer) = (longer, shorter);
        // For very short names, one edit is too weak a signal unless only the case differs.
        if (shorter.Length < 3 || longer.Length - shorter.Length > 1) return false;

        var index = 0;
        while (index < shorter.Length && SameCharacter(shorter[index], longer[index])) index++;
        if (longer.Length != shorter.Length)
            return string.Compare(shorter, index, longer, index + 1, shorter.Length - index, StringComparison.OrdinalIgnoreCase) == 0;
        if (index == shorter.Length) return false;
        if (string.Compare(shorter, index + 1, longer, index + 1, shorter.Length - index - 1, StringComparison.OrdinalIgnoreCase) == 0)
            return true;

        // Adjacent transpositions are a common typing error.
        return index + 1 < shorter.Length && SameCharacter(shorter[index], longer[index + 1]) &&
            SameCharacter(shorter[index + 1], longer[index]) &&
            string.Compare(shorter, index + 2, longer, index + 2, shorter.Length - index - 2, StringComparison.OrdinalIgnoreCase) == 0;

        static bool SameCharacter(char left, char right) => char.ToUpperInvariant(left) == char.ToUpperInvariant(right);
    }
}
