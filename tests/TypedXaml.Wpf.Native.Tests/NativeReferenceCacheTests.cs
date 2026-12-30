using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Compiler;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeReferenceCacheTests : IDisposable
{
    private static readonly PortableExecutableReference Core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
    private readonly NativeReferenceCache cache = new();
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("typed-xaml-refs-");
    private string PathFor(string name) => Path.Combine(folder.FullName, name);
    public void Dispose() => folder.Delete(recursive: true);

    private PortableExecutableReference Read(string path) =>
        cache.Read(new[] { path }, p => (p, MetadataReferenceProperties.Assembly), TestContext.Current.CancellationToken).Single();

    private static byte[] Emit(string name, string type, OutputKind kind = OutputKind.DynamicallyLinkedLibrary,
        MetadataReference? linkedModule = null)
    {
        var compilation = CSharpCompilation.Create(name,
            new[] { CSharpSyntaxTree.ParseText($"public class {type} {{}}") },
            linkedModule is null ? new[] { Core } : new[] { Core, linkedModule },
            new CSharpCompilationOptions(kind, deterministic: true));
        using var output = new MemoryStream();
        var result = compilation.Emit(output, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return output.ToArray();
    }

    [Fact]
    public void Same_size_and_timestamp_cannot_hide_replacement_deletion_or_undo()
    {
        var file = PathFor("Models.dll");
        var original = Emit("Models", "Original");
        var changed = Emit("Models", "Replaced");
        Assert.Equal(original.Length, changed.Length);
        File.WriteAllBytes(file, original);
        var timestamp = File.GetLastWriteTimeUtc(file);
        var first = Read(file);
        Assert.Same(first, Read(file));
        File.WriteAllBytes(file, changed);
        File.SetLastWriteTimeUtc(file, timestamp);
        var second = Read(file);
        Assert.NotSame(first, second);
        Assert.NotNull(Model(second, "Replaced"));
        Assert.Null(Model(second, "Original"));
        Assert.NotNull(Model(first, "Original"));
        File.WriteAllBytes(file, original);
        Assert.NotNull(Model(Read(file), "Original"));
        File.Delete(file);
        Assert.Throws<FileNotFoundException>(() => Read(file));

        static INamedTypeSymbol? Model(MetadataReference reference, string type) =>
            CSharpCompilation.Create("App", references: new[] { Core, reference }).GetTypeByMetadataName(type);
    }

    [Fact]
    public void Duplicate_paths_keep_their_distinct_aliases_and_embedding_settings_in_order()
    {
        var file = PathFor("Models.dll");
        File.WriteAllBytes(file, Emit("Models", "Loan"));
        var properties = MetadataReferenceProperties.Assembly;
        var entries = Enumerable.Range(0, 128)
            .Select(i => (file, properties.WithAliases(ImmutableArray.Create("alias" + i)))).ToArray();
        ImmutableArray<PortableExecutableReference> Load() =>
            cache.Read(entries, item => item, TestContext.Current.CancellationToken);
        var initial = Load();
        entries[0] = (file, properties.WithAliases(ImmutableArray.Create("changed")));
        entries[1] = (file, properties.WithEmbedInteropTypes(true));
        var updated = Load();
        Assert.Equal("changed", Assert.Single(updated[0].Properties.Aliases));
        Assert.True(updated[1].Properties.EmbedInteropTypes);
        Assert.Equal(128, updated.Length);
        for (int i = 2; i < updated.Length; i++)
        {
            Assert.Same(initial[i], updated[i]);
            Assert.Equal("alias" + i, Assert.Single(updated[i].Properties.Aliases));
        }
    }

    [Fact]
    public void Assemblies_with_linked_modules_are_resolved_from_disk_again()
    {
        var module = PathFor("Extras.netmodule");
        File.WriteAllBytes(module, Emit("Extras", "Remote", OutputKind.NetModule));
        var reference = MetadataReference.CreateFromFile(module, MetadataReferenceProperties.Module);
        var file = PathFor("Models.dll");
        File.WriteAllBytes(file, Emit("Models", "Local", linkedModule: reference));
        var initial = Read(file);
        Assert.NotSame(initial, Read(file));
        Assert.Equal(MetadataReference.CreateFromFile(file).FilePath, initial.FilePath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid")]
    public void A_cache_hit_still_honors_cancellation_and_malformed_input_uses_normal_Roslyn_diagnostics(string content)
    {
        var file = PathFor("Models.dll");
        File.WriteAllBytes(file, Emit("Models", "Loan"));
        _ = Read(file);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            cache.Read(new[] { file }, p => (p, MetadataReferenceProperties.Assembly), cancelled.Token));
        File.WriteAllText(file, content);
        string[] Errors(MetadataReference reference) => CSharpCompilation.Create("App", references: new[] { Core, reference })
            .GetDiagnostics(TestContext.Current.CancellationToken).Select(issue => issue.ToString()).ToArray();
        var expected = Errors(MetadataReference.CreateFromFile(file));
        Assert.Contains(expected, message => message.Contains("CS0009", StringComparison.Ordinal));
        Assert.Equal(expected, Errors(Read(file)));
    }
}
