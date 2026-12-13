using System.Globalization;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfLayoutLength
{
    internal static bool TryParse(string text, out double length)
    {
        var token = text.Trim();
        var multiplier = 1d;
        var suffix = token.Length >= 2 ? token.Substring(token.Length - 2).ToLowerInvariant() : "";
        if (suffix is "px" or "in" or "cm" or "pt")
        {
            multiplier = suffix switch
            {
                "in" => 96d,
                "cm" => 96d / 2.54d,
                "pt" => 96d / 72d,
                _ => 1d
            };
            token = token.Substring(0, token.Length - 2);
        }

        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out length)) return false;
        length *= multiplier;
        return !double.IsNaN(length) && !double.IsInfinity(length);
    }
}
