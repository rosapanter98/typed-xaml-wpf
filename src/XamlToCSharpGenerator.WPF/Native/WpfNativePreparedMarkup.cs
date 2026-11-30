using System.Xml.Linq;
using XamlToCSharpGenerator.Build.Tasks;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativePreparedMarkup
{
    internal static string Serialize(string authoredText, XDocument prepared) =>
        NativeXamlSourceMap.TryPreserveAuthoredLayout(authoredText, prepared) ??
        prepared.ToString(SaveOptions.DisableFormatting);
}
