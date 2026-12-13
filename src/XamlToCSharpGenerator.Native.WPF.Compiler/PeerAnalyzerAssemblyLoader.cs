using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

// This executable is compiler tooling. Analyzer loading is never emitted into a consumer.
internal sealed class PeerAnalyzerAssemblyLoader(bool collectible) : IAnalyzerAssemblyLoader, IDisposable
{
    private readonly List<AnalyzerContext>? contexts = collectible ? [] : null;
    private readonly List<string> directories = [];
    private readonly Dictionary<string, Assembly> loaded = new(StringComparer.OrdinalIgnoreCase);

    public void AddDependencyLocation(string fullPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(fullPath))!;
        if (!directories.Contains(directory, StringComparer.OrdinalIgnoreCase)) directories.Add(directory);
    }

    public Assembly LoadFromPath(string fullPath)
    {
        fullPath = Path.GetFullPath(fullPath);
        AddDependencyLocation(fullPath);
        if (loaded.TryGetValue(fullPath, out var assembly)) return assembly;
        var context = new AnalyzerContext(Path.GetDirectoryName(fullPath)!, directories, contexts is not null);
        contexts?.Add(context);
        using var stream = File.OpenRead(fullPath);
        return loaded[fullPath] = context.LoadFromStream(stream);
    }

    public void Dispose()
    {
        if (contexts is null) return;
        foreach (var context in contexts) context.Unload();
    }

    private sealed class AnalyzerContext(string primaryDirectory, IReadOnlyList<string> directories, bool collectible)
        : AssemblyLoadContext(isCollectible: collectible)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            // Generator interfaces and Roslyn symbols must retain the host's identity.
            if (name.Name is "Microsoft.CodeAnalysis" or "Microsoft.CodeAnalysis.CSharp")
            {
                var host = name.Name == "Microsoft.CodeAnalysis" ? typeof(Compilation).Assembly : typeof(Microsoft.CodeAnalysis.CSharp.CSharpCompilation).Assembly;
                if (name.Version is not null && name.Version > host.GetName().Version)
                    throw new FileLoadException("Analyzer requires a newer Roslyn compiler: " + name);
                return host;
            }
            foreach (var host in Default.Assemblies)
                if (AssemblyName.ReferenceMatchesDefinition(host.GetName(), name)) return host;
            foreach (var directory in new[] { primaryDirectory }.Concat(directories).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var candidate = Path.Combine(directory, name.Name + ".dll");
                if (File.Exists(candidate) && AssemblyName.ReferenceMatchesDefinition(AssemblyName.GetAssemblyName(candidate), name))
                {
                    using var stream = File.OpenRead(candidate);
                    return LoadFromStream(stream);
                }
            }
            return null;
        }
    }
}
