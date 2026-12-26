using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

const string toolDirectory = "tools/netstandard2.0/";
const string nativeDirectory = "buildTransitive/native/net8.0/";
var sourceLinkKind = new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A");

if (args.Length is not (4 or 5) || !IsCommit(args[2]) || !IsCommit(args[3]))
{
    Console.Error.WriteLine("Usage: PackageSourceProvenance <package.nupkg> <symbols.snupkg> <package-git-sha> <compiler-git-sha> [checkout-root]");
    return 2;
}

try
{
    using var package = ZipFile.OpenRead(args[0]);
    using var symbols = ZipFile.OpenRead(args[1]);
    var uncheckedSymbols = symbols.Entries.Select(entry => entry.FullName)
        .Where(path => path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
        .ToHashSet(StringComparer.Ordinal);
    var checkout = args.Length == 5 ? Path.GetFullPath(args[4]) : null;
    if (package.Entries.Any(entry => entry.FullName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)))
        throw new InvalidDataException("Debug symbols belong in the .snupkg archive.");

    const string product = "rosapanter98/typed-xaml-wpf";
    const string sharedCompiler = "rosapanter98/XamlToCSharpGenerator";
    const string bindingEngine = "TypedXaml.Wpf.Core.dll";
    (string Assembly, string SourcePath)[] sharedAssemblies =
    [
        ("XamlToCSharpGenerator.Compiler.dll",
            "src/XamlToCSharpGenerator.Compiler/XamlSourceGeneratorCompilerHost.cs"),
        ("XamlToCSharpGenerator.Core.dll",
            "src/XamlToCSharpGenerator.Core/Parsing/XamlTokenSplitSemantics.cs"),
        ("XamlToCSharpGenerator.ExpressionSemantics.dll",
            "src/XamlToCSharpGenerator.ExpressionSemantics/CSharpMarkupExpressionSemantics.cs"),
        ("XamlToCSharpGenerator.Framework.Abstractions.dll",
            "src/XamlToCSharpGenerator.Framework.Abstractions/XamlFrameworkParserSettings.cs"),
        ("XamlToCSharpGenerator.MiniLanguageParsing.dll",
            "src/XamlToCSharpGenerator.MiniLanguageParsing/Text/TopLevelTextParser.cs")
    ];

    foreach (var assembly in sharedAssemblies.Select(item => item.Assembly).Prepend(bindingEngine))
    {
        var toolPath = toolDirectory + assembly;
        var nativePath = nativeDirectory + assembly;
        if (!ReadEntry(package, toolPath).AsSpan().SequenceEqual(ReadEntry(package, nativePath)))
            throw new InvalidDataException($"{nativePath} does not match {toolPath} byte for byte.");
    }

    Verify(toolDirectory + "TypedXaml.Wpf.Generator.dll", product, args[2],
        "src/TypedXaml.Wpf.Generator/WpfXamlSourceGenerator.cs", checkout);
    Verify(toolDirectory + "TypedXaml.Wpf.Components.dll", product, args[2],
        "src/TypedXaml.Wpf.Components/WpfComponentGenerator.cs", checkout);
    Verify(toolDirectory + bindingEngine, product, args[2],
        "src/TypedXaml.Wpf.Core/Native/WpfNativeBindingCompiler.cs", checkout);
    var compilerCheckout = checkout is null ? null : Path.Combine(checkout, "external", "XamlToCSharpGenerator");
    foreach (var (assembly, sourcePath) in sharedAssemblies)
        Verify(toolDirectory + assembly, sharedCompiler, args[3], sourcePath, compilerCheckout);
    Verify(nativeDirectory + "TypedXaml.Wpf.Compiler.dll", product, args[2],
        "src/TypedXaml.Wpf.Compiler/Program.cs", checkout);
    foreach (var target in new[] { "net8.0", "net48" })
        Verify($"buildTransitive/tasks/{target}/TypedXaml.Wpf.Build.Tasks.dll", product, args[2],
            "src/TypedXaml.Wpf.Build.Tasks/WxsgPrepareNativeXaml.cs", checkout);
    foreach (var target in new[] { "net8.0-windows", "net48" })
        Verify($"tools/design-time/{target}/TypedXaml.Wpf.DesignTime.dll", product, args[2],
            "src/TypedXaml.Wpf.DesignTime/BindExtension.cs", checkout);
    if (uncheckedSymbols.Count != 0)
        throw new InvalidDataException($"Missing source checks for {string.Join(", ", uncheckedSymbols)}.");
    return 0;

    void Verify(string assemblyPath, string repository, string commit, string sourcePath, string? gitDirectory)
    {
        var assembly = Path.GetFileNameWithoutExtension(assemblyPath);
        using var image = new MemoryStream(ReadEntry(package, assemblyPath), writable: false);
        using var pe = new PEReader(image);
        var metadata = pe.GetMetadataReader();
        if (!metadata.IsAssembly || metadata.GetString(metadata.GetAssemblyDefinition().Name) != assembly)
            throw new InvalidDataException($"{assembly}: packaged DLL has the wrong assembly name.");

        var symbolPath = Path.ChangeExtension(assemblyPath, ".pdb");
        var pdbBytes = ReadEntry(symbols, symbolPath);
        uncheckedSymbols.Remove(symbolPath);
        using var stream = new MemoryStream(pdbBytes, writable: false);
        using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
        var pdb = provider.GetMetadataReader();
        var header = pdb.DebugMetadataHeader ?? throw new InvalidDataException($"{assembly}: missing portable PDB header.");
        var id = new BlobContentId(header.Id);
        var entries = pe.ReadDebugDirectory();
        var portableCodeView = entries.Where(entry => entry.Type == DebugDirectoryEntryType.CodeView && entry.IsPortableCodeView).ToArray();
        if (portableCodeView.Length != 1)
            throw new InvalidDataException($"{assembly}: expected exactly one portable CodeView entry.");
        var codeViewEntry = portableCodeView[0];
        var codeView = pe.ReadCodeViewDebugDirectoryData(codeViewEntry);
        if (codeView.Guid != id.Guid || codeViewEntry.Stamp != id.Stamp || codeView.Age != 1 ||
            Path.GetFileName(codeView.Path.Replace('\\', '/')) != assembly + ".pdb")
            throw new InvalidDataException($"{assembly}: the portable PDB does not match the DLL's CodeView entry.");

        // The PE checksum covers the PDB content with its ID bytes zeroed.
        var checksumEntries = entries.Where(item => item.Type == DebugDirectoryEntryType.PdbChecksum).ToArray();
        if (checksumEntries.Length != 1)
            throw new InvalidDataException($"{assembly}: expected exactly one PDB checksum entry.");
        var checksum = pe.ReadPdbChecksumDebugDirectoryData(checksumEntries[0]);
        var bytesForChecksum = (byte[])pdbBytes.Clone();
        bytesForChecksum.AsSpan(header.IdStartOffset, header.Id.Length).Clear();
        if (checksum.AlgorithmName != "SHA256" || !SHA256.HashData(bytesForChecksum).AsSpan().SequenceEqual(checksum.Checksum.AsSpan()))
            throw new InvalidDataException($"{assembly}: the portable PDB does not match the DLL's SHA-256 checksum.");

        var documentHandles = pdb.Documents.Where(handle =>
        {
            var path = pdb.GetString(pdb.GetDocument(handle).Name).Replace('\\', '/');
            return path == sourcePath || path.EndsWith("/" + sourcePath, StringComparison.Ordinal);
        }).ToArray();
        if (documentHandles.Length != 1 || !HasSourceLine(pdb, documentHandles[0]))
            throw new InvalidDataException($"{assembly}: expected a unique PDB document with a source line for {sourcePath}.");
        var document = pdb.GetDocument(documentHandles[0]);
        var documentPath = pdb.GetString(document.Name);

        var module = MetadataTokens.EntityHandle(TableIndex.Module, 1);
        var sourceLinks = pdb.GetCustomDebugInformation(module).Select(pdb.GetCustomDebugInformation)
            .Where(info => pdb.GetGuid(info.Kind) == sourceLinkKind).ToArray();
        if (sourceLinks.Length != 1)
            throw new InvalidDataException($"{assembly}: expected exactly one module Source Link record.");
        using var sourceLink = JsonDocument.Parse(pdb.GetBlobBytes(sourceLinks[0].Value));
        var url = ResolveSourceLink(sourceLink.RootElement, documentPath);
        var expected = $"https://raw.githubusercontent.com/{repository}/{commit.ToLowerInvariant()}/{sourcePath}";
        if (!string.Equals(url, expected, StringComparison.Ordinal))
            throw new InvalidDataException($"{assembly}: {documentPath} maps to {url ?? "<no URL>"}, expected {expected}.");

        Console.WriteLine($"{assemblyPath}: {documentPath} -> {url}");
        Console.WriteLine($"{assembly}: CodeView path {codeView.Path}");
        if (gitDirectory is not null)
        {
            VerifyGitSource(pdb, document, gitDirectory, commit, sourcePath);
            if (!IsNormalizedPath(codeView.Path, "/_typedxaml_artifacts/"))
                throw new InvalidDataException($"{assembly}: the CodeView PDB path is not under /_typedxaml_artifacts/.");
            if (documentPath != "/_/" + sourcePath)
                throw new InvalidDataException($"{assembly}: the authored PDB document path is not /_/{sourcePath}.");
            foreach (var handle in pdb.Documents)
            {
                var path = pdb.GetString(pdb.GetDocument(handle).Name);
                if (!IsNormalizedPath(path, "/_/") && !IsNormalizedPath(path, "/_typedxaml_artifacts/"))
                    throw new InvalidDataException($"{assembly}: non-normalized PDB document path {path}.");
            }
            Console.WriteLine($"{assembly}: verified Git blob bytes and normalized paths.");
        }
    }
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                               BadImageFormatException or JsonException or InvalidOperationException or ArgumentException or Win32Exception)
{
    Console.Error.WriteLine("Package source provenance verification failed. " + error.Message);
    return 1;
}

static void VerifyGitSource(MetadataReader pdb, Document document, string directory, string commit, string sourcePath)
{
    if (!Path.Exists(Path.Combine(directory, ".git")))
        throw new InvalidDataException($"Expected a Git checkout at {directory}.");
    Func<Stream, byte[]> hashSource = pdb.GetGuid(document.HashAlgorithm).ToString("D") switch
    {
        "ff1816ec-aa5e-4d10-87f7-6f4963833460" => SHA1.HashData,
        "8829d00f-11b8-4213-878b-770e8597ac16" => SHA256.HashData,
        "d99cfeb1-8c43-444a-8a6c-b61269d2a0bf" => SHA384.HashData,
        "ef2d1afc-6550-46d6-b14b-d70afe9a5566" => SHA512.HashData,
        _ => throw new InvalidDataException($"{sourcePath}: missing or unsupported PDB document hash algorithm.")
    };
    var expected = pdb.GetBlobBytes(document.Hash);
    if (expected.Length == 0)
        throw new InvalidDataException($"{sourcePath}: missing PDB document checksum.");

    var start = new ProcessStartInfo("git")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true
    };
    start.ArgumentList.Add("-C");
    start.ArgumentList.Add(directory);
    start.ArgumentList.Add("cat-file");
    start.ArgumentList.Add("blob");
    start.ArgumentList.Add(commit + ":" + sourcePath);
    start.Environment["GIT_NO_LAZY_FETCH"] = "1";
    start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";

    using var git = Process.Start(start) ?? throw new InvalidOperationException("Could not start Git.");
    var stderr = git.StandardError.ReadToEndAsync();
    var actual = hashSource(git.StandardOutput.BaseStream);
    git.WaitForExit();
    var error = stderr.GetAwaiter().GetResult();
    if (git.ExitCode != 0)
        throw new InvalidDataException($"Git could not read {commit}:{sourcePath}. {error.Trim()}");
    if (!actual.AsSpan().SequenceEqual(expected))
        throw new InvalidDataException($"{commit}:{sourcePath} bytes do not match the PDB document checksum.");
}

static bool IsNormalizedPath(string path, string prefix) =>
    path.StartsWith(prefix, StringComparison.Ordinal) &&
    path[prefix.Length..].Split('/').All(segment => segment.Length != 0 && segment is not ("." or "..") &&
        !segment.Contains('\\') && !segment.Contains(':') && !segment.Any(char.IsControl));

static byte[] ReadEntry(ZipArchive archive, string path)
{
    var entries = archive.Entries.Where(entry => entry.FullName == path).ToArray();
    if (entries.Length != 1)
        throw new InvalidDataException($"Expected exactly one archive entry named {path}.");
    using var input = entries[0].Open();
    using var bytes = new MemoryStream();
    input.CopyTo(bytes);
    return bytes.ToArray();
}

static bool IsCommit(string value) => value.Length == 40 && value.All(Uri.IsHexDigit);

static bool HasSourceLine(MetadataReader pdb, DocumentHandle document)
{
    foreach (var handle in pdb.MethodDebugInformation)
    {
        var method = pdb.GetMethodDebugInformation(handle);
        foreach (var point in method.GetSequencePoints())
        {
            if (!point.IsHidden && (point.Document.IsNil ? method.Document : point.Document) == document)
                return true;
        }
    }
    return false;
}

static string? ResolveSourceLink(JsonElement root, string document)
{
    var maps = root.EnumerateObject().Where(property => property.NameEquals("documents")).ToArray();
    if (maps.Length != 1 || maps[0].Value.ValueKind != JsonValueKind.Object)
        throw new InvalidDataException("Source Link must define exactly one documents map.");

    // Exact rules win, followed by the longest matching wildcard prefix.
    var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string? url = null;
    var specificity = -1;
    foreach (var rule in maps[0].Value.EnumerateObject())
    {
        var pattern = rule.Name;
        var value = rule.Value.ValueKind == JsonValueKind.String ? rule.Value.GetString() : null;
        var wildcard = pattern.IndexOf('*');
        if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(value) || !keys.Add(pattern) ||
            (wildcard < 0 ? value.Contains('*') : wildcard != pattern.Length - 1 || value.Count(c => c == '*') != 1))
            throw new InvalidDataException("Invalid or duplicate Source Link mapping.");

        if (wildcard < 0)
        {
            if (string.Equals(document, pattern, StringComparison.OrdinalIgnoreCase))
            {
                url = value;
                specificity = int.MaxValue;
            }
        }
        else if (wildcard > specificity && document.StartsWith(pattern[..wildcard], StringComparison.OrdinalIgnoreCase))
        {
            var relative = document[wildcard..].Replace('\\', '/');
            var encodedPath = string.Join('/', relative.Split('/').Select(Uri.EscapeDataString));
            url = value.Replace("*", encodedPath, StringComparison.Ordinal);
            specificity = wildcard;
        }
    }
    return url;
}
