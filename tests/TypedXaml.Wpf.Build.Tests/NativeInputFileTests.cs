#nullable enable
using System.IO;
using System.Text;
using TypedXaml.Wpf.Build.Tasks;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class NativeInputFileTests
{
    [Theory]
    [InlineData("windows-1252", false)]
    [InlineData("iso-8859-1", false)]
    [InlineData("utf-8", false)]
    [InlineData("utf-8", true)]
    [InlineData("utf-16", true)]
    [InlineData(null, false)]
    public void Text_follows_the_byte_order_mark_and_the_XML_declaration(string? name, bool mark)
    {
        var text = (name is null ? "" : $"<?xml version=\"1.0\" encoding=\"{name}\"?>\r\n") +
            "<TextBlock Text=\"bl\u00e5b\u00e6r\" />" + new string(' ', 300);
        var encoding = name is null ? new UTF8Encoding(false) :
            CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        using var file = new MemoryStream();
        if (mark) file.Write(encoding.GetPreamble());
        file.Write(name == "utf-8" ? new UTF8Encoding(false).GetBytes(text) : encoding.GetBytes(text));
        file.Position = 0;
        Assert.Equal(text, NativeInputFile.ReadText(file));
    }
}
