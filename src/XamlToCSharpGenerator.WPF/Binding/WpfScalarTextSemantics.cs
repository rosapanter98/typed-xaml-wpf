// Portions adapted from dotnet/wpf v10.0.0, System.Xaml/Parser/XamlText.cs (MIT).
// Copyright (c) .NET Foundation and Contributors.
// See notices/dotnet-wpf-LICENSE.txt.
using System.Text;
using XamlToCSharpGenerator.Core.Models;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Apply WPF scalar-text rules to already XML-decoded text and CDATA runs.</summary>
internal static class WpfScalarTextSemantics
{
    internal static bool TryGetValue(XamlPropertyElement property, out string value)
    {
        value = string.Empty;
        var text = new StringBuilder();
        var whitespaceOnly = true;
        if (property.TextSegments.IsDefault)
        {
            // Older callers have one raw run. TextContent has already lost its edges.
            if (property.RawTextContent is not { } raw) return false;
            Paste(text, raw, property.PreserveWhitespace, ref whitespaceOnly);
        }
        else
        {
            foreach (var segment in property.TextSegments)
                Paste(text, segment, property.PreserveWhitespace, ref whitespaceOnly);
        }

        // XamlScanner.HaveAccumulatedText does not enqueue an empty buffer. This
        // includes preserved CR-only text after Paste has removed its CRs.
        if (text.Length == 0) return false;
        if (property.PreserveWhitespace)
        {
            value = text.ToString();
            return true;
        }
        if (whitespaceOnly) return false;

        // A scalar has no surrounding object children: XamlPullParser applies
        // both edge trims. CR has already been collapsed by the default path.
        var start = 0;
        var end = text.Length;
        while (start < end && IsScalarEdgeWhitespace(text[start])) start++;
        while (end > start && IsScalarEdgeWhitespace(text[end - 1])) end--;
        if (start == end) return false;
        value = text.ToString(start, end - start);
        return true;
    }

    private static void Paste(StringBuilder target, string run, bool preserveWhitespace, ref bool whitespaceOnly)
    {
        var runIsWhitespace = IsWhitespace(run);
        if (preserveWhitespace)
        {
            foreach (var character in run)
                if (character != '\r') target.Append(character);
        }
        else if (!runIsWhitespace)
        {
            var hadLeadingWhitespace = IsWhitespace(run[0]);
            var hadTrailingWhitespace = IsWhitespace(run[run.Length - 1]);
            var existingTrailingWhitespace = false;
            if (target.Length != 0)
            {
                if (whitespaceOnly) target.Clear();
                else existingTrailingWhitespace = IsWhitespace(target[target.Length - 1]);
            }

            // Scanner text/CDATA kinds can differ for leading whitespace-only
            // runs. Their only scalar effect is leading space, removed above.
            if (hadLeadingWhitespace && !whitespaceOnly && !existingTrailingWhitespace)
                target.Append(' ');
            target.Append(CollapseWhitespace(run));
            if (hadTrailingWhitespace) target.Append(' ');
        }
        // WPF ignores a separate whitespace-only run once text is accumulated;
        // comments and CDATA boundaries must not create a separator themselves.
        whitespaceOnly &= runIsWhitespace;
    }

    private static bool IsWhitespace(string value)
    {
        foreach (var character in value)
            if (!IsWhitespace(character)) return false;
        return true;
    }

    private static bool IsWhitespace(char character) => character is ' ' or '\t' or '\n' or '\r';
    private static bool IsScalarEdgeWhitespace(char character) => character is ' ' or '\t' or '\n';

    private static string CollapseWhitespace(string value)
    {
        var collapsed = new StringBuilder(value.Length);
        var index = 0;
        while (index < value.Length)
        {
            if (!IsWhitespace(value[index]))
            {
                collapsed.Append(value[index++]);
                continue;
            }

            var end = index + 1;
            while (end < value.Length && IsWhitespace(value[end])) end++;
            if (index != 0 && end != value.Length && !SuppressEastAsianSpace(value, index, end))
                collapsed.Append(' ');
            index = end;
        }
        return collapsed.ToString();
    }

    private static bool SuppressEastAsianSpace(string value, int start, int end)
    {
        // WPF suppresses only LF followed by exactly one more XML-whitespace
        // character, surrounded by the listed East Asian code points.
        if (value[start] != '\n' || end - start != 2 || value[start - 1] < 0x1100) return false;
        var before = start < 2 ? value[0] : UnicodeScalar(value, start - 1, start - 2);
        if (!IsEastAsian(before)) return false;
        var after = end + 1 >= value.Length ? value[end] : UnicodeScalar(value, end, end);
        return IsEastAsian(after);
    }

    private static int UnicodeScalar(string value, int singleIndex, int pairIndex)
    {
        var high = value[pairIndex];
        var low = value[pairIndex + 1];
        if (!char.IsHighSurrogate(high) || !char.IsLowSurrogate(low)) return value[singleIndex];
        // Deliberately retain WPF v10's legacy 0x1000 offset, rather than replacing
        // it with Unicode's 0x10000 offset and changing compatibility behavior.
        return (((high & 0x03FF) << 10) | (low & 0x03FF)) + 0x1000;
    }

    private static bool IsEastAsian(int value) => value is
        >= 0x1100 and <= 0x11FF or
        >= 0x2E80 and <= 0x2FD5 or
        >= 0x2FF0 and <= 0x2FFB or
        >= 0x3040 and <= 0x319F or
        >= 0x31F0 and <= 0xA4CF or
        >= 0xAC00 and <= 0xD7A3 or
        >= 0xF900 and <= 0xFAFF or
        >= 0xFF00 and <= 0xFFEF or
        >= 0x20000 and <= 0x2A6D6 or
        >= 0x2F800 and <= 0x2FA1D;
}
