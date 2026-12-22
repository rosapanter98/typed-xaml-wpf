using System.Collections.Immutable;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Build.Tasks;

namespace TypedXaml.Wpf.Compiler;

internal sealed class CompilationManifest
{
    internal required string AssemblyName { get; init; }
    internal string? ResourceConstantFingerprints { get; init; }
    internal bool ValidateResourceKeys { get; init; }
    internal bool ImplicitProperties { get; init; }
    internal bool ImplicitExtensions { get; init; }
    internal bool HotReload { get; init; }
    internal bool DirectBindings { get; init; }
    internal bool DirectTwoWayBindings { get; init; }
    internal bool DirectBindingsReport { get; init; }
    internal string? SharedInputs { get; init; }
    internal required IReadOnlyDictionary<string, string> PeerHashes { get; init; }
    internal string? PreviousBindingContext { get; init; }
    internal IReadOnlyDictionary<string, string>? PreviousObjects { get; init; }
    internal required string ProjectDirectory { get; init; }
    internal required string IntermediateDirectory { get; init; }
    internal required CSharpCommandLineArguments Arguments { get; init; }
    internal required ImmutableArray<ManifestItem> Sources { get; init; }
    internal required ImmutableArray<ManifestItem> References { get; init; }
    internal required ImmutableArray<ManifestItem> Analyzers { get; init; }
    internal required ImmutableArray<ManifestItem> AdditionalFiles { get; init; }
    internal required ImmutableArray<ManifestItem> AnalyzerConfigs { get; init; }
    internal required ImmutableArray<ManifestItem> Pages { get; init; }
    internal required ImmutableArray<ManifestItem> ContextPages { get; init; }
    internal required ImmutableArray<ManifestItem> ReferencedResourcePages { get; init; }

    private static string? ReadResourceConstantSnapshot(XElement root)
    {
        var snapshot = (string?)root.Attribute(XName.Get("ResourceConstantFingerprints", NativeInputFile.SnapshotNamespace));
        if (string.IsNullOrEmpty(snapshot)) return null;
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(snapshot)));
        return string.Equals(digest, (string?)root.Attribute("ResourceConstantDigest"), StringComparison.Ordinal) ? snapshot : null;
    }

    internal static CompilationManifest Read(string path, bool reusePages = false)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root ?? throw new InvalidDataException("The manifest has no root.");
        if (root.Name != "NativeCompilation") throw new InvalidDataException("Expected a NativeCompilation manifest.");
        var project = Path.GetFullPath(Required(root, "ProjectDirectory"));
        var intermediate = Required(root, "IntermediateDirectory");
        intermediate = Path.GetFullPath(Path.IsPathRooted(intermediate) ? intermediate : Path.Combine(project, intermediate));
        var sources = Items(root, "Sources", project);
        var arguments = new List<string> { "/nologo", "/nostdlib+", "/out:" + Path.Combine(intermediate, Required(root, "AssemblyName") + ".dll") };
        Add("LangVersion", "/langversion:"); Add("DefineConstants", "/define:"); Add("Nullable", "/nullable:");
        Add("PlatformTarget", "/platform:"); Add("OutputType", "/target:"); Add("CodePage", "/codepage:");
        Add("ChecksumAlgorithm", "/checksumalgorithm:"); Add("WarningLevel", "/warn:");
        var ruleSet = (string?)root.Attribute("RuleSet");
        if (!string.IsNullOrWhiteSpace(ruleSet)) arguments.Add("/ruleset:" + Path.GetFullPath(Path.IsPathRooted(ruleSet) ? ruleSet : Path.Combine(project, ruleSet)));
        AddBoolean("AllowUnsafeBlocks", "/unsafe"); AddBoolean("CheckForOverflowUnderflow", "/checked");
        AddBoolean("Optimize", "/optimize"); AddBoolean("Deterministic", "/deterministic");
        var namespaces = string.Join(";", new[] { (string?)root.Attribute("InterceptorsNamespaces"), (string?)root.Attribute("InterceptorsPreviewNamespaces") }
            .Where(value => !string.IsNullOrEmpty(value)));
        if (namespaces.Length != 0) arguments.Add("/features:InterceptorsNamespaces=" + namespaces);
        Add("Features", "/features:");
        AddBoolean("TreatWarningsAsErrors", "/warnaserror");
        Add("NoWarn", "/nowarn:", warningList: true); Add("WarningsAsErrors", "/warnaserror+:", warningList: true);
        Add("WarningsNotAsErrors", "/warnaserror-:", warningList: true);
        arguments.AddRange(sources.Select(source => source.Path));
        return new CompilationManifest
        {
            AssemblyName = Required(root, "AssemblyName"), ProjectDirectory = project, IntermediateDirectory = intermediate,
            Arguments = CSharpCommandLineParser.Default.Parse(arguments, project, sdkDirectory: null, additionalReferenceDirectories: null),
            Sources = sources, References = Items(root, "References", project), Analyzers = Items(root, "Analyzers", project),
            AdditionalFiles = Items(root, "AdditionalFiles", project), AnalyzerConfigs = Items(root, "AnalyzerConfigs", project),
            PeerHashes = root.Elements(XName.Get("PeerFile", NativeInputFile.SnapshotNamespace))
                .ToDictionary(file => Required(file, "Path"), file => Required(file, "SHA256"), StringComparer.OrdinalIgnoreCase),
            ResourceConstantFingerprints = ReadResourceConstantSnapshot(root),
            // A standalone export must be self-contained even when replaying a private build request.
            SharedInputs = reusePages
                ? (string?)root.Attribute(XName.Get("SharedInputs", NativeInputFile.SnapshotNamespace)) : null,
            PreviousBindingContext = reusePages
                ? (string?)root.Attribute(XName.Get("PreviousBindingContext", NativeInputFile.SnapshotNamespace)) : null,
            PreviousObjects = reusePages
                ? root.Elements(XName.Get("PreviousObject", NativeInputFile.SnapshotNamespace))
                    .ToDictionary(file => Required(file, "Path"), file => Required(file, "SHA256"), StringComparer.Ordinal)
                : null,
            ValidateResourceKeys = (bool?)root.Attribute("ValidateResourceKeys") ?? false,
            ImplicitProperties = (bool?)root.Attribute("ImplicitProperties") ?? false,
            ImplicitExtensions = (bool?)root.Attribute("ImplicitExtensions") ?? false,
            HotReload = (bool?)root.Attribute("HotReload") ?? false,
            DirectBindings = (bool?)root.Attribute("DirectBindings") ?? false,
            DirectTwoWayBindings = (bool?)root.Attribute("DirectTwoWayBindings") ?? false,
            DirectBindingsReport = (bool?)root.Attribute("DirectBindingsReport") ?? false,
            Pages = Items(root, "Pages", project),
            ContextPages = Items(root, "ContextPages", project),
            ReferencedResourcePages = Items(root, "ReferencedResourcePages", project)
        };

        void Add(string name, string prefix, bool warningList = false)
        {
            var value = (string?)root.Attribute(name);
            if (!string.IsNullOrWhiteSpace(value)) arguments.Add(prefix + (warningList ? value.Replace(';', ',') : value));
        }
        void AddBoolean(string name, string prefix)
        {
            var value = (string?)root.Attribute(name);
            if (string.IsNullOrWhiteSpace(value)) return;
            if (!bool.TryParse(value, out var parsed)) throw new InvalidDataException("Invalid " + name + ": " + value);
            arguments.Add(prefix + (parsed ? "+" : "-"));
        }
    }

    private static ImmutableArray<ManifestItem> Items(XElement root, string group, string project)
    {
        var items = ImmutableArray.CreateBuilder<ManifestItem>();
        foreach (var item in root.Element(group)?.Elements("Item") ?? [])
        {
            var path = Required(item, "Path");
            path = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(project, path));
            var snapshotHash = (string?)item.Attribute(XName.Get(NativeInputFile.SnapshotHashAttribute, NativeInputFile.SnapshotNamespace));
            var metadata = item.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration &&
                attribute.Name.LocalName != "Path" && attribute.Name.NamespaceName != NativeInputFile.SnapshotNamespace)
                .ToImmutableDictionary(attribute => attribute.Name.LocalName, attribute => attribute.Value, StringComparer.OrdinalIgnoreCase);
            items.Add(new ManifestItem(path, metadata, snapshotHash ?? "")
            {
                PreviousSupport = (string?)item.Attribute(XName.Get("PreviousSupport", NativeInputFile.SnapshotNamespace))
            });
        }
        return items.ToImmutable();
    }

    private static string Required(XElement element, string attribute) =>
        !string.IsNullOrWhiteSpace((string?)element.Attribute(attribute)) ? element.Attribute(attribute)!.Value :
            throw new InvalidDataException("Missing manifest attribute " + attribute + ".");
}

internal sealed record ManifestItem(string Path, ImmutableDictionary<string, string> Metadata, string SnapshotHash)
{
    internal string? PreviousSupport { get; init; }
    internal string Get(string name) => Metadata.TryGetValue(name, out var value) ? value : string.Empty;

    internal Stream OpenInput() => NativeInputFile.OpenRead(Path, SnapshotHash);
    internal string ReadInputText() => NativeInputFile.ReadAllText(Path, SnapshotHash);
}
