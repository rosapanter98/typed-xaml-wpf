using System.Security.Cryptography;
using System.Text;
using System.Xml;
using XamlToCSharpGenerator.Build.Tasks;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

/// <summary>Publishes a standalone CLI candidate through the shared immutable protocol.</summary>
internal sealed class NativeCliPublication : IDisposable
{
    private readonly NativePublicationStore store;
    private readonly XmlDocument request;
    private readonly string signature;
    private bool disposed;

    internal NativeCliPublication(XmlDocument request, CompilationManifest manifest)
    {
        this.request = request;
        signature = Fingerprint(request, manifest.ProjectDirectory);
        store = new NativePublicationStore(manifest.IntermediateDirectory);
        store.ValidateOwner(request);
        StagingDirectory = store.NewStagingDirectory();
        CandidateDirectory = Path.Combine(StagingDirectory, "candidate");
    }

    internal static XmlDocument ReadRequest(string manifestPath, CompilationManifest manifest)
    {
        var request = LoadXml(Path.GetFullPath(manifestPath));
        var root = request.DocumentElement;
        if (root is null || root.Name != "NativeCompilation" || root.NamespaceURI.Length != 0)
            throw new InvalidDataException("Expected a NativeCompilation manifest.");
        if (string.IsNullOrWhiteSpace(root.GetAttribute("ProjectName")))
            throw new InvalidDataException("Default Native CLI publication requires an explicit nonempty ProjectName.");

        var project = Path.GetFullPath(Required(root, "ProjectDirectory"));
        var intermediate = Resolve(project, Required(root, "IntermediateDirectory"));
        if (!SamePath(project, manifest.ProjectDirectory) ||
            !SamePath(intermediate, manifest.IntermediateDirectory) ||
            Required(root, "AssemblyName") != manifest.AssemblyName)
            throw new InvalidDataException("Native CLI publication identity does not match the parsed compilation manifest.");

        root.SetAttribute("ProjectDirectory", manifest.ProjectDirectory);
        root.SetAttribute("IntermediateDirectory", manifest.IntermediateDirectory);
        root.SetAttribute("AssemblyName", manifest.AssemblyName);
        root.SetAttribute("ContextSourcePath", Path.Combine(manifest.IntermediateDirectory, "wxsg", NativePublicationStore.SourceFileName));
        root.RemoveAttribute("PublicationSchemaVersion");
        foreach (XmlElement item in request.SelectNodes("/NativeCompilation/*/Item")!)
            item.SetAttribute("Path", Resolve(manifest.ProjectDirectory, Required(item, "Path")));
        var ruleSet = root.GetAttribute("RuleSet");
        if (!string.IsNullOrWhiteSpace(ruleSet))
            root.SetAttribute("RuleSet", Resolve(manifest.ProjectDirectory, ruleSet));

        return request;
    }

    internal string StagingDirectory { get; }
    internal string CandidateDirectory { get; }
    internal Exception? CleanupFailure { get; private set; }

    internal NativePublication Publish(CancellationToken cancellationToken, object gate)
    {
        if (disposed) throw new ObjectDisposedException(nameof(NativeCliPublication));
        ArgumentNullException.ThrowIfNull(gate);
        cancellationToken.ThrowIfCancellationRequested();
        var candidate = LoadXml(Path.Combine(CandidateDirectory, "outputs.xml"));
        using var mutation = store.AcquireMutation(cancellationToken.ThrowIfCancellationRequested);
        var prepared = store.Prepare(request, signature, candidate, CandidateDirectory, StagingDirectory);
        var current = store.ReadCurrent();
        var unchanged = current is not null && current.Document.OuterXml == prepared.Document.OuterXml;
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (unchanged) return current!;
            store.Commit(prepared);
            return prepared;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { store.RemoveStagingDirectory(StagingDirectory); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The caller can report cleanup without masking a compiler failure
            // or treating an already complete commit as a partial publication.
            CleanupFailure = error;
        }
    }

    private static string Fingerprint(XmlDocument canonicalRequest, string projectDirectory)
    {
        var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (XmlElement item in canonicalRequest.SelectNodes("/NativeCompilation/*/Item")!)
            paths.Add(item.GetAttribute("Path"));
        var toolDirectory = Path.GetDirectoryName(typeof(NativeCliPublication).Assembly.Location)
            ?? throw new InvalidOperationException("The Native CLI tool directory is unavailable.");
        AddToolDirectory(toolDirectory);
        foreach (XmlElement analyzer in canonicalRequest.SelectNodes("/NativeCompilation/Analyzers/Item")!)
            AddToolDirectory(Path.GetDirectoryName(analyzer.GetAttribute("Path"))!);
        var projectConfig = Path.Combine(projectDirectory, "xaml-sourcegen.config.json");
        paths.Add(projectConfig);
        var textInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { projectConfig };
        foreach (XmlElement item in canonicalRequest.SelectNodes(
                     "/NativeCompilation/Sources/Item | /NativeCompilation/Pages/Item | /NativeCompilation/ContextPages/Item | " +
                     "/NativeCompilation/AdditionalFiles/Item | /NativeCompilation/AnalyzerConfigs/Item")!)
            textInputs.Add(item.GetAttribute("Path"));
        var ruleSet = canonicalRequest.DocumentElement!.GetAttribute("RuleSet");
        if (!string.IsNullOrWhiteSpace(ruleSet)) paths.Add(ruleSet);

        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, new UTF8Encoding(false), leaveOpen: true);
        writer.Write("WXSG Native CLI publication fingerprint v1");
        writer.Write(canonicalRequest.OuterXml);
        foreach (var path in paths)
        {
            writer.Write(path);
            var exists = File.Exists(path);
            writer.Write(exists);
            if (!exists) continue;
            using var stream = textInputs.Contains(path) ? NativeInputFile.OpenRead(path) : File.OpenRead(path);
            writer.Write(SHA256.HashData(stream));
        }
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));

        void AddToolDirectory(string directory)
        {
            if (!Directory.Exists(directory)) return;
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                var extension = Path.GetExtension(path);
                if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    paths.Add(Path.GetFullPath(path));
            }
        }
    }

    private static string Required(XmlElement element, string attribute)
    {
        var value = element.GetAttribute(attribute);
        return !string.IsNullOrWhiteSpace(value) ? value
            : throw new InvalidDataException("Missing native manifest attribute " + attribute + ".");
    }

    private static string Resolve(string projectDirectory, string path) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(projectDirectory, path));

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);

    private static XmlDocument LoadXml(string path)
    {
        var document = new XmlDocument { XmlResolver = null };
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        document.Load(reader);
        return document;
    }
}
