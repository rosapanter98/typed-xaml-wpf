using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Native.WPF.Compiler;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeCSharpSourceParserTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(32)]
    public void Parsing_preserves_source_identity_text_encoding_and_diagnostics(int count)
    {
        var paths = Enumerable.Range(0, count).Select(i => $"E:/TestSpace/wxsg/parser/File{i}.cs").ToArray();
        var options = new CSharpParseOptions(LanguageVersion.CSharp9, preprocessorSymbols: new[] { "TEST" });
        SourceText Read(string path) => SourceText.From(
            "#if TEST\nnamespace Sample;\nclass Example { string Text = \"æ\"; }\n#else\ninvalid } syntax\n#endif\n",
            Encoding.Unicode, SourceHashAlgorithm.Sha256);
        var actual = NativeCSharpSourceParser.Parse(paths, Read, options, 4, TestContext.Current.CancellationToken);
        Assert.Equal(count, actual.Length);
        for (var index = 0; index < count; index++)
        {
            var expected = CSharpSyntaxTree.ParseText(Read(paths[index]), options, paths[index], TestContext.Current.CancellationToken);
            Assert.Equal(expected.FilePath, actual[index].FilePath);
            Assert.Equal(expected.Options, actual[index].Options);
            Assert.Equal(expected.GetText().ToString(), actual[index].GetText().ToString());
            Assert.Equal(expected.GetText().Encoding, actual[index].GetText().Encoding);
            Assert.Equal(expected.GetText().ChecksumAlgorithm, actual[index].GetText().ChecksumAlgorithm);
            Assert.Equal(expected.GetText().GetChecksum(), actual[index].GetText().GetChecksum());
            Assert.Equal(expected.GetDiagnostics().Select(d => d.ToString()), actual[index].GetDiagnostics().Select(d => d.ToString()));
        }
    }

    [Fact]
    public void Reads_remain_ordered_and_duplicate_paths_keep_the_first_spelling()
    {
        var unique = Enumerable.Range(0, 8).Select(i => $"E:/TestSpace/wxsg/parser/File{i}.cs").ToArray();
        var paths = unique.Take(4).Concat(new[] { unique[0].ToUpperInvariant() }).Concat(unique.Skip(4));
        var reads = new List<string>();
        var actual = NativeCSharpSourceParser.Parse(paths, path =>
        {
            reads.Add(path);
            return SourceText.From("class Example {}", Encoding.UTF8);
        }, CSharpParseOptions.Default, 4, TestContext.Current.CancellationToken);
        Assert.Equal(unique, reads);
        Assert.Equal(unique, actual.Select(tree => tree.FilePath));
    }

    [Fact]
    public void Cancellation_stops_future_source_reads_before_parallel_parsing()
    {
        using var cancellation = new CancellationTokenSource();
        int reads = 0;
        var paths = Enumerable.Range(0, 8).Select(i => $"E:/TestSpace/wxsg/parser/File{i}.cs");
        Assert.Throws<OperationCanceledException>(() => NativeCSharpSourceParser.Parse(paths, path =>
        {
            if (++reads == 2) cancellation.Cancel();
            return SourceText.From("class Example {}", Encoding.UTF8);
        }, CSharpParseOptions.Default, 4, cancellation.Token));
        Assert.Equal(2, reads);
    }
}
