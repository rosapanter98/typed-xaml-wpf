using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Compiler;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCSharpSourceParserTests
{
    [Fact]
    public void Analyzer_configuration_reuse_requires_the_same_verified_text_paths_and_order()
    {
        var worker = new NativeCSharpSourceParser.WorkerCache();
        var project = System.IO.Path.GetFullPath("Views/.editorconfig");
        var nested = System.IO.Path.GetFullPath("Views/Admin/.editorconfig");
        var page = System.IO.Path.GetFullPath("Views/View.xaml");
        const string body = "[*.xaml]\nbuild_metadata.AdditionalFiles.TypedXaml = ";
        var original = ImmutableArray.Create((project, body + "first"), (nested, body + "nested"));
        var first = NativeCSharpSourceParser.ParseConfigs(original, worker);
        Assert.Equal("first", first.GetOptionsForSourcePath(page).AnalyzerOptions["build_metadata.additionalfiles.typedxaml"]);
        Assert.Same(first, NativeCSharpSourceParser.ParseConfigs(original.ToArray().ToImmutableArray(), worker));
        var reordered = NativeCSharpSourceParser.ParseConfigs(original.Reverse().ToImmutableArray(), worker);
        Assert.NotSame(first, reordered);
        var changed = NativeCSharpSourceParser.ParseConfigs(original.SetItem(0, (project, body + "other")), worker);
        Assert.Equal("other", changed.GetOptionsForSourcePath(page).AnalyzerOptions["build_metadata.additionalfiles.typedxaml"]);
        var moved = NativeCSharpSourceParser.ParseConfigs(original.SetItem(0,
            (System.IO.Path.GetFullPath("Other/.editorconfig"), body + "other")), worker);
        Assert.Empty(moved.GetOptionsForSourcePath(page).AnalyzerOptions);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(32)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(256)]
    public void Parsing_preserves_source_identity_text_encoding_and_diagnostics(int count)
    {
        var paths = Enumerable.Range(0, count).Select(i => $"Fixtures/Parser/File{i}.cs").ToArray();
        var options = new CSharpParseOptions(LanguageVersion.CSharp9, preprocessorSymbols: new[] { "TEST" });
        SourceText Read(string path) => SourceText.From(
            "#if TEST\nnamespace Sample;\nclass Example { string Text = \"æ\"; }\n#else\ninvalid } syntax\n#endif\n",
            Encoding.Unicode, SourceHashAlgorithm.Sha256);
        var actual = NativeCSharpSourceParser.Parse(paths, Read, options, TestContext.Current.CancellationToken);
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
        var unique = Enumerable.Range(0, 8).Select(i => $"Fixtures/Parser/File{i}.cs").ToArray();
        var paths = unique.Take(4).Concat(new[] { unique[0].ToUpperInvariant() }).Concat(unique.Skip(4));
        var reads = new List<string>();
        var actual = NativeCSharpSourceParser.Parse(paths, path =>
        {
            reads.Add(path);
            return SourceText.From("class Example {}", Encoding.UTF8);
        }, CSharpParseOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(unique, reads);
        Assert.Equal(unique, actual.Select(tree => tree.FilePath));
    }

    [Fact]
    public void Large_batch_preserves_first_path_spelling_and_reports_the_first_failure_in_project_order()
    {
        var paths = Enumerable.Range(0, 256).Select(i => $"File{i}.cs").ToArray();
        var duplicate = paths.Append("FILE0.cs");
        var actual = NativeCSharpSourceParser.Parse(duplicate, _ => SourceText.From("class Item {}"),
            CSharpParseOptions.Default, TestContext.Current.CancellationToken);
        Assert.Equal(paths, actual.Select(tree => tree.FilePath));

        var first = new System.IO.IOException("First snapshot changed");
        var error = Assert.Throws<System.IO.IOException>(() => NativeCSharpSourceParser.Parse(paths, path => path switch
        {
            "File3.cs" => throw first,
            "File130.cs" => throw new System.IO.IOException("Later snapshot changed"),
            _ => SourceText.From("class Item {}")
        }, CSharpParseOptions.Default, TestContext.Current.CancellationToken));
        Assert.Same(first, error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(180)]
    public void Worker_verifies_all_sources_and_reuses_only_unchanged_trees(int count)
    {
        var cache = new NativeCSharpSourceParser.WorkerCache();
        var paths = Enumerable.Range(0, count).Select(i => $"File{i}.cs").ToArray();
        var contents = paths.ToDictionary(path => path, _ => "class Item {}");
        var opens = 0;
        SyntaxTree[] Read() => cache.Parse(paths, path =>
        {
            Interlocked.Increment(ref opens);
            return new System.IO.MemoryStream(Encoding.UTF8.GetBytes(contents[path]));
        }, path => Digest(contents[path]), Encoding.UTF8, SourceHashAlgorithm.Sha256,
            CSharpParseOptions.Default, TestContext.Current.CancellationToken).ToArray();

        var first = Read();
        var same = Read();
        Assert.Equal(count * 2, opens);
        for (var i = 0; i < count; i++) Assert.Same(first[i], same[i]);

        contents[paths[0]] = "class Changed {}";
        var changed = Read();
        Assert.NotSame(first[0], changed[0]);
        Assert.Equal("class Changed {}", changed[0].GetText().ToString());
        for (var i = 1; i < count; i++) Assert.Same(first[i], changed[i]);
    }

    [Fact]
    public void Worker_honors_parse_settings_path_spelling_and_snapshot_availability()
    {
        var cache = new NativeCSharpSourceParser.WorkerCache();
        const string text = "#if ENABLED\nclass Active {}\n#endif";
        var encoding = Encoding.UTF8;
        var checksum = SourceHashAlgorithm.Sha256;
        var options = CSharpParseOptions.Default;
        var path = "View.cs";
        var hash = Digest(text);
        var missing = false;
        SyntaxTree Read() => cache.Parse(new[] { path }, _ => missing
                ? throw new System.IO.IOException("Input changed")
                : new System.IO.MemoryStream(Encoding.UTF8.GetBytes(text)),
            _ => hash, encoding, checksum, options, TestContext.Current.CancellationToken).Single();

        var first = Read();
        missing = true;
        Assert.Throws<System.IO.IOException>(() => Read());
        missing = false;
        options = options.WithPreprocessorSymbols("ENABLED");
        var enabled = Read();
        Assert.NotSame(first, enabled);
        Assert.NotEmpty(enabled.GetRoot(TestContext.Current.CancellationToken).ChildNodes());
        encoding = Encoding.ASCII;
        Assert.Equal(Encoding.ASCII, Read().GetText().Encoding);
        checksum = SourceHashAlgorithm.Sha1;
        Assert.Equal(SourceHashAlgorithm.Sha1, Read().GetText().ChecksumAlgorithm);
        path = "VIEW.cs";
        Assert.Equal(path, Read().FilePath);
        hash = string.Empty;
        Assert.NotSame(Read(), Read());
    }

    private static string Digest(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Cancellation_stops_future_source_reads_before_parallel_parsing()
    {
        using var cancellation = new CancellationTokenSource();
        int reads = 0;
        var paths = Enumerable.Range(0, 8).Select(i => $"Fixtures/Parser/File{i}.cs");
        Assert.Throws<OperationCanceledException>(() => NativeCSharpSourceParser.Parse(paths, path =>
        {
            if (++reads == 2) cancellation.Cancel();
            return SourceText.From("class Example {}", Encoding.UTF8);
        }, CSharpParseOptions.Default, cancellation.Token));
        Assert.Equal(2, reads);
    }
}
