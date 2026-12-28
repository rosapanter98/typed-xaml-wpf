using System.Collections.Generic;

namespace TypedXaml.Wpf.Build.Tasks;

public sealed partial class WxsgCheckTranslations
{
    // Match the common composite-format grammar on desktop and modern .NET.
    // Do not render a translator's format: even a legal alignment can request
    // a very large output, and a value's format string belongs to its type.
    private static string? FormatProblem(string text, int count)
    {
        const string malformed = "contains an invalid composite format. Use {0}, {1}, etc. and double literal braces.";
        var seen = new HashSet<int>();
        var cursor = 0;
        while (cursor < text.Length)
        {
            var c = text[cursor++];
            if (c is not ('{' or '}') || Take(c)) continue;
            if (c == '}' || !Number(out var index)) return malformed;
            if (index >= count)
                return $"refers to placeholder {{{index}}} outside the XAML argument range 0–{count - 1}.";
            seen.Add(index);
            Spaces();
            if (Take(','))
            {
                Spaces();
                Take('-');
                if (!Number(out _)) return malformed;
                Spaces();
            }
            if (Take(':'))
            {
                while (cursor < text.Length && text[cursor] != '}')
                    if (text[cursor++] == '{') return malformed;
            }
            if (!Take('}')) return malformed;
        }
        for (var i = 0; i < count; i++)
            if (!seen.Contains(i)) return $"is missing placeholder {{{i}}} required by the XAML.";
        return null;

        bool Take(char expected)
        {
            if (cursor >= text.Length || text[cursor] != expected) return false;
            cursor++;
            return true;
        }

        void Spaces() { while (Take(' ')) { } }

        bool Number(out int value)
        {
            value = 0;
            var start = cursor;
            // String.Format stops consuming index and alignment digits once
            // the accumulated value reaches one million.
            while (cursor < text.Length && text[cursor] is >= '0' and <= '9' && value < 1_000_000)
                value = value * 10 + (text[cursor++] - '0');
            return cursor > start && (cursor == text.Length || text[cursor] is < '0' or > '9');
        }
    }
}
