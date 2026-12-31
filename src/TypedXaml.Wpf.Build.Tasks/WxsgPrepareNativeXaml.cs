using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Runs isolated native binding preparation with the actual project compilation inputs.</summary>
public sealed class WxsgPrepareNativeXaml : Microsoft.Build.Utilities.Task, ICancelableTask
{
    [Required] public ITaskItem[] Pages { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] ContextPages { get; set; } = Array.Empty<ITaskItem>();
    public bool ValidateResourceKeys { get; set; }
    public bool ImplicitProperties { get; set; }
    public bool ImplicitExtensions { get; set; }
    public bool HotReload { get; set; }
    public bool DirectBindings { get; set; }
    public bool DirectTwoWayBindings { get; set; }
    public bool DirectBindingsReport { get; set; }
    public ITaskItem[] ResourceProjectReferences { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] ResourceDirectProjects { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] ResourceCopyLocalFiles { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] ResourceAssemblyCandidates { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] ResourceSatelliteReferences { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Sources { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] References { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Analyzers { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] AdditionalFiles { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] AnalyzerConfigs { get; set; } = Array.Empty<ITaskItem>();
    [Required] public string CompilerAssembly { get; set; } = string.Empty;
    public string ReadyToRunCompilerAssembly { get; set; } = string.Empty;
    public string DotNetHostPath { get; set; } = string.Empty;
    public string ReadyToRun { get; set; } = string.Empty;
    public bool ReuseCompilerProcess { get; set; }
    public bool AutomaticCompilerReuse { get; set; }
    public string SdkVersion { get; set; } = string.Empty;
    public string TargetFramework { get; set; } = string.Empty;
    public string SkipGenerators { get; set; } = string.Empty;
    public bool BuildProfile { get; set; }
    public int TimeoutSeconds { get; set; } = 300;
    [Required] public string ProjectDirectory { get; set; } = string.Empty;
    [Required] public string IntermediateDirectory { get; set; } = string.Empty;
    [Required] public string AssemblyName { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string LangVersion { get; set; } = string.Empty;
    public string DefineConstants { get; set; } = string.Empty;
    public string Nullable { get; set; } = string.Empty;
    public string AllowUnsafeBlocks { get; set; } = string.Empty;
    public string CheckForOverflowUnderflow { get; set; } = string.Empty;
    public string PlatformTarget { get; set; } = string.Empty;
    public string OutputType { get; set; } = string.Empty;
    public string Features { get; set; } = string.Empty;
    public string InterceptorsNamespaces { get; set; } = string.Empty;
    public string InterceptorsPreviewNamespaces { get; set; } = string.Empty;
    public string CodePage { get; set; } = string.Empty;
    public string ChecksumAlgorithm { get; set; } = string.Empty;
    public string Optimize { get; set; } = string.Empty;
    public string Deterministic { get; set; } = string.Empty;
    public string WarningLevel { get; set; } = string.Empty;
    public string TreatWarningsAsErrors { get; set; } = string.Empty;
    public string NoWarn { get; set; } = string.Empty;
    public string WarningsAsErrors { get; set; } = string.Empty;
    public string WarningsNotAsErrors { get; set; } = string.Empty;
    public string RuleSet { get; set; } = string.Empty;
    [Output] public ITaskItem[] PreparedPages { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] GeneratedSources { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] LocalizedFormats { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] ContextSources { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] WrittenFiles { get; set; } = Array.Empty<ITaskItem>();
    [Output] public bool PreparationSkipped { get; set; }
    [Output] public bool UsedReadyToRun { get; set; }
    [Output] public string ResolvedCompilerAssembly { get; set; } = string.Empty;
    [Output] public string ResolvedDotNetHost { get; set; } = string.Empty;

    private readonly object gate = new();
    private bool cancelled;
    private static bool HasSnapshot(string group) =>
        group is "Sources" or "Pages" or "ContextPages" or "AdditionalFiles" or "AnalyzerConfigs";
    private static readonly Regex DiagnosticLine = new(
        @"^(?<file>.*)\((?<line>\d+),(?<column>\d+)(?:,(?<endLine>\d+),(?<endColumn>\d+))?\): (?<severity>error|warning) (?<code>[^:]+): (?<message>.*)$", RegexOptions.CultureInvariant);

    public override bool Execute()
    {
        var profile = BuildProfile ? new NativeBuildProfile() : null;
        NativePublicationStore? store = null;
        string? staging = null;
        try
        {
            if (TimeoutSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(TimeoutSeconds), "TypedXamlCompilerTimeoutSeconds must be a positive number of seconds.");
            ProjectDirectory = Path.GetFullPath(ProjectDirectory);
            IntermediateDirectory = FullPath(IntermediateDirectory);
            CompilerAssembly = FullPath(CompilerAssembly);
            var runCompiler = Pages.Length != 0 || ValidateResourceKeys && ContextPages.Length != 0;
            if (runCompiler && !File.Exists(CompilerAssembly))
            {
                Log.LogError(null, "TX0304", null, null, 0, 0, 0, 0,
                    "TypedXaml.Wpf could not find its Native compiler at '{0}'. Check the package installation.", CompilerAssembly);
                return false;
            }
            var launch = runCompiler
                ? NativeCompilerLaunch.Resolve(CompilerAssembly,
                    ReadyToRunCompilerAssembly.Length == 0 ? "" : FullPath(ReadyToRunCompilerAssembly),
                    DotNetHostPath, ReadyToRun)
                : null;
            if (launch is not null)
            {
                UsedReadyToRun = launch.UsedReadyToRun;
                ResolvedCompilerAssembly = launch.CompilerAssembly;
                ResolvedDotNetHost = launch.Executable;
            }
            store = new NativePublicationStore(IntermediateDirectory);
            var snapshotHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var referencedResources = Array.Empty<ITaskItem>();
            var constantEvidence = string.Empty;
            if (ResourceProjectReferences.Length != 0 && runCompiler &&
                (ValidateResourceKeys || Pages.Select(page => FullPath(page.ItemSpec)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Any(path => PageMayUseTypedResources(path, snapshotHashes))))
            {
                var constants = new NativeProjectResourceConstants(ResourceDirectProjects, ResourceCopyLocalFiles);
                referencedResources = NativeProjectResourceCatalog.Read(ResourceProjectReferences, ResourceAssemblyCandidates,
                    ResourceSatelliteReferences, ThrowIfCancelled, constants);
                constantEvidence = constants.Snapshot;
            }
            var manifest = CreateManifest(referencedResources, constantEvidence);
            if (Log.HasLoggedErrors) return false;
            var peerHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var signature = InputSignature(manifest, launch, snapshotHashes, peerHashes, out var fingerprints);
            var sharedInputs = fingerprints?.SharedInputs ?? string.Empty;
            profile?.InputsReady();
            bool repair;
            NativePublication? publication;
            using (store.AcquireMutation(ThrowIfCancelled))
            {
                publication = store.ReadCurrentForOwner(manifest,
                    WxsgAcquireIntermediateLease.TakeOwner(BuildEngine, IntermediateDirectory));
                // Repair runs need a fresh structured report for every page, even
                // when the previous publication matches all compilation inputs.
                repair = runCompiler && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TYPEDXAML_REPAIR_REPORTS"));
                if (repair) publication = null;
                PreparationSkipped = publication?.InputSignature == signature;
                if (PreparationSkipped)
                {
                    foreach (var warning in publication!.Warnings) ReplayWarning(warning);
                    if (Log.HasLoggedErrors) return false;
                    SetOutputs(publication);
                }
            }
            profile?.Checked(PreparationSkipped, repair, publication, fingerprints);
            if (!PreparationSkipped)
            {
                staging = store.NewStagingDirectory();
                var candidateRoot = Path.Combine(staging, "candidate");
                XmlDocument candidate;
                if (launch is null)
                {
                    candidate = new XmlDocument { XmlResolver = null };
                    candidate.LoadXml("<NativeOutputs />");
                }
                else
                {
                    var inputs = Path.Combine(staging, NativeTemporaryContext.ManifestFileName);
                    WriteCompilerRequest(inputs, manifest, referencedResources, constantEvidence, snapshotHashes,
                        peerHashes, sharedInputs, publication);
                    var warnings = new List<BuildWarningEventArgs>();
                    // Only the previous verified publication knows which generators ran.
                    // Keep SDK, Toolkit, peer-free and explicit workers isolated.
                    // A source-only edit can reuse this process but WriteCompilerRequest
                    // still requires the complete shared inputs before reusing any page.
                    var prior = publication?.Document.DocumentElement;
                    string? automaticScope = null;
                    var workerInputs = fingerprints!.WorkerInputs;
                    if (AutomaticCompilerReuse && !ReuseCompilerProcess && prior != null &&
                        prior.GetAttribute("WorkerInputs") == workerInputs)
                    {
                        if (prior.GetAttribute("PeerFree") == "true") automaticScope = "peer-free:" + workerInputs;
                        else if (prior.GetAttribute("ToolkitReuse") == "true") automaticScope = "toolkit:" + workerInputs;
                        else if (CheckSdkGenerators && prior.GetAttribute("SdkReuse") == "true") automaticScope = "sdk:" + workerInputs;
                        else if (prior.GetAttribute("ReuseBlockedBy") is { Length: > 0 } blocker)
                            Log.LogMessage(MessageImportance.Low, "Typed XAML starts a new compiler process because {0} is not known to be safe to reuse. " +
                                "Set TypedXamlReuseCompilerProcess to true to allow it.", blocker);
                    }
                    profile?.StartingCompiler(AutomaticCompilerReuse);
                    if (!RunCompiler(launch, inputs, candidateRoot, warnings, automaticScope, profile)) return false;
                    profile?.CompilerFinished();
                    candidate = LoadXml(Path.Combine(candidateRoot, "outputs.xml"));
                    RecordWarnings(candidate, warnings);
                    fingerprints.Stamp(candidate.DocumentElement!);
                }
                // Reject incomplete candidates before installing any immutable files. Build
                // MSBuild items only from the final publication, never from private staging.
                ValidateSelection(candidate);
                var reused = candidate.SelectNodes("/NativeOutputs/Reuse")!;
                profile?.Prepared(candidate, reused.Count, publication);
                List<NativeWarning>? retainedCoverage = null;
                if (reused.Count != 0)
                {
                    foreach (XmlElement marker in reused)
                        if (!snapshotHashes.TryGetValue(marker.GetAttribute("OriginalPath"), out var digest) ||
                            digest != marker.GetAttribute("InputHash"))
                            throw new InvalidDataException("Native reuse does not match the current input snapshot.");
                    if (DirectBindingsReport && publication is not null)
                        retainedCoverage = RetainCoverage(publication, candidate, reused);
                    Log.LogMessage(MessageImportance.Low, "Typed XAML reused {0} of {1} prepared pages.", reused.Count, Pages.Length);
                }
                using var mutation = store.AcquireMutation(ThrowIfCancelled);
                var prepared = store.Prepare(manifest, signature, candidate, candidateRoot, staging, publication, fingerprints?.WorkerInputs);
                SetOutputs(prepared);
                lock (gate)
                {
                    if (cancelled) return false;
                    // The build holds the exclusive intermediate lease. A matching record
                    // already returned above, and Prepare verified every new or reused file.
                    // Only the standalone CLI allows overlapping publishers.
                    store.Commit(prepared);
                }
                if (retainedCoverage is not null)
                    foreach (var report in retainedCoverage)
                        ReplayWarning(report);
            }
            Log.LogMessage(MessageImportance.Low, PreparationSkipped
                ? "WXSG native preparation is unchanged; reused {0} prepared pages."
                : "WXSG native preparation completed for {0} pages.", PreparedPages.Length);
            profile?.Report(Log, PreparedPages.Length);
            return !Log.HasLoggedErrors;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                   XmlException or ArgumentException or InvalidDataException or InvalidOperationException or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            Log.LogError(null, "TX0306", null, null, 0, 0, 0, 0, error.Message);
            return false;
        }
        finally
        {
            if (staging is not null && store is not null)
            {
                try { store.RemoveStagingDirectory(staging); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                {
                    Log.LogMessage(MessageImportance.Low, "Native private staging cleanup: {0}", error.Message);
                }
            }
        }
    }

    private bool PageMayUseTypedResources(string path, Dictionary<string, string> snapshotHashes)
    {
        ThrowIfCancelled();
        var bytes = NativeInputFile.ReadAllBytes(path);
        using var hash = SHA256.Create();
        // Record the exact page examined here for both the cache signature and the worker's snapshot check.
        snapshotHashes.Add(path, BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", string.Empty));
        using var stream = new MemoryStream(bytes, writable: false);
        var text = NativeInputFile.ReadText(stream);
        if (text.Contains(":Resource") || text.Contains("StaticResource")) return true;
        if (!text.Contains("&#")) return false;

        // Numeric XML references are decoded before the compiler sees a markup extension head.
        // Project-level XAML prefixes may be implicit, as in the page selection pass.
        using var xml = new XmlTextReader(new StringReader(text))
            { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        try
        {
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || !xml.MoveToFirstAttribute()) continue;
                do
                {
                    if (xml.Value.Contains(":Resource") || xml.Value.Contains("StaticResource")) return true;
                } while (xml.MoveToNextAttribute());
                xml.MoveToElement();
            }
        }
        catch (XmlException)
        {
            // Let the compiler diagnose malformed selected XAML with the full project context.
            return true;
        }
        return false;
    }

    private static void WriteCompilerRequest(string outputPath, XmlDocument manifest, ITaskItem[] referencedResources, string constantEvidence,
        Dictionary<string, string> snapshotHashes, Dictionary<string, string> peerHashes, string sharedInputs, NativePublication? previous)
    {
        // Overlay private snapshot attributes as we stream the request. The retained
        // manifest stays untouched, including custom AdditionalFiles metadata.
        const string ns = NativeInputFile.SnapshotNamespace;
        using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new XmlTextWriter(new StreamWriter(output, new UTF8Encoding(false), 16384));
        var root = manifest.DocumentElement!;
        Start(root);
        writer.WriteAttributeString("xmlns", "snapshot", null, ns);
        writer.WriteAttributeString("snapshot", "SharedInputs", ns, sharedInputs);
        if (constantEvidence.Length != 0)
            writer.WriteAttributeString("snapshot", "ResourceConstantFingerprints", ns, constantEvidence);

        var prior = previous?.Document.DocumentElement;
        Dictionary<string, XmlElement>? pages = null;
        // Keep diagnostic ordering and warning promotion in the compiler's
        // normal page pass. Informational coverage can follow unchanged pages.
        if (previous is not null && prior is not null && prior.GetAttribute("SharedInputs") == sharedInputs &&
            prior.HasAttribute("BindingContext") && !previous.HasBlockingWarnings)
        {
            pages = new Dictionary<string, XmlElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var page in previous.Outputs.Where(entry => entry.Name == "Page"))
            {
                var orig = page.GetAttribute("OriginalPath");
                if (!previous.NeedsWarningCheck(orig) && !pages.ContainsKey(orig)) pages.Add(orig, page);
            }
            writer.WriteAttributeString("snapshot", "PreviousBindingContext", ns, prior.GetAttribute("BindingContext"));
        }

        foreach (XmlElement section in root)
        {
            var catalog = section.Name == "ReferencedResourcePages";
            if (!catalog && !HasSnapshot(section.Name))
            {
                section.WriteTo(writer);
                continue;
            }
            Start(section);
            var index = 0;
            foreach (XmlElement item in section)
            {
                Start(item);
                var path = item.GetAttribute("Path");
                if (catalog)
                    writer.WriteAttributeString("CatalogContent", referencedResources[index++].GetMetadata("CatalogContent"));
                else if (snapshotHashes.TryGetValue(path, out var digest))
                {
                    if (section.Name == "Pages" && pages is not null && pages.TryGetValue(path, out var page) &&
                        page.GetAttribute("InputHash") == digest)
                        writer.WriteAttributeString("snapshot", "PreviousSupport", ns, page.GetAttribute("BindingSupport"));
                    writer.WriteAttributeString("snapshot", NativeInputFile.SnapshotHashAttribute, ns, digest);
                }
                item.WriteContentTo(writer);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        // A changed compilation still needs every semantic check. Supply only
        // output fingerprints so identical results need not be staged again.
        if (previous is not null && pages is null)
            foreach (var entry in previous.Objects)
                WriteFile("PreviousObject", entry.Key, entry.Value.Digest);
        foreach (var peer in peerHashes)
            WriteFile("PeerFile", peer.Key, peer.Value);
        writer.WriteEndElement();

        void Start(XmlElement element)
        {
            writer.WriteStartElement(element.Name);
            foreach (XmlAttribute attribute in element.Attributes) attribute.WriteTo(writer);
        }

        void WriteFile(string name, string path, string digest)
        {
            writer.WriteStartElement("snapshot", name, ns);
            writer.WriteAttributeString("Path", path);
            writer.WriteAttributeString("SHA256", digest);
            writer.WriteEndElement();
        }
    }

    private XmlDocument CreateManifest(ITaskItem[] referencedResources, string constantEvidence)
    {
        var xml = new XmlDocument { XmlResolver = null };
        var root = xml.CreateElement("NativeCompilation");
        xml.AppendChild(root);
        foreach (var pair in new[]
        {
            ("SchemaVersion", "2"), ("ProjectName", ProjectName),
            ("SdkVersion", SdkVersion), ("TargetFramework", TargetFramework),
            ("AssemblyName", AssemblyName), ("ProjectDirectory", ProjectDirectory),
            ("IntermediateDirectory", IntermediateDirectory),
            ("ContextSourcePath", Path.Combine(IntermediateDirectory, "wxsg", NativeTemporaryContext.SourceFileName)),
            ("LangVersion", LangVersion),
            ("DefineConstants", DefineConstants), ("Nullable", Nullable),
            ("AllowUnsafeBlocks", AllowUnsafeBlocks), ("CheckForOverflowUnderflow", CheckForOverflowUnderflow),
            ("Features", Features),
            ("InterceptorsNamespaces", InterceptorsNamespaces),
            ("InterceptorsPreviewNamespaces", InterceptorsPreviewNamespaces),
            ("CodePage", CodePage),
            ("ChecksumAlgorithm", ChecksumAlgorithm),
            ("Optimize", Optimize),
            ("Deterministic", Deterministic),
            ("WarningLevel", WarningLevel),
            ("TreatWarningsAsErrors", TreatWarningsAsErrors),
            ("NoWarn", NoWarn),
            ("WarningsAsErrors", WarningsAsErrors),
            ("WarningsNotAsErrors", WarningsNotAsErrors),
            ("RuleSet", RuleSet),
            ("PlatformTarget", PlatformTarget), ("OutputType", OutputType)
        }) root.SetAttribute(pair.Item1, pair.Item2 ?? string.Empty);
        if (constantEvidence.Length != 0)
        {
            using var hash = SHA256.Create();
            root.SetAttribute("ResourceConstantDigest", HashText(hash, constantEvidence));
        }
        if (ValidateResourceKeys) root.SetAttribute("ValidateResourceKeys", "true");
        if (ImplicitProperties) root.SetAttribute("ImplicitProperties", "true");
        if (ImplicitExtensions) root.SetAttribute("ImplicitExtensions", "true");
        if (HotReload) root.SetAttribute("HotReload", "true");
        if (DirectBindings) root.SetAttribute("DirectBindings", "true");
        if (DirectBindings && DirectTwoWayBindings) root.SetAttribute("DirectTwoWayBindings", "true");
        if (DirectBindingsReport) root.SetAttribute("DirectBindingsReport", "true");
        Add("Sources", Sources);
        Add("References", References, "Aliases", "EmbedInteropTypes");
        Add("Analyzers", Analyzers);
        Add("AdditionalFiles", AdditionalFiles, "SourceItemGroup", "TargetPath");
        Add("AnalyzerConfigs", AnalyzerConfigs);
        Add("Pages", Pages, "TargetPath", "SourceItemGroup", "PhysicalTargetPath", "NamespaceOnly", "TypedXamlActiveBranches");
        Add("ContextPages", ContextPages, "TargetPath", "SourceItemGroup", "PhysicalTargetPath", "NamespaceOnly");
        if (referencedResources.Length != 0)
            Add("ReferencedResourcePages", referencedResources, "TargetPath", "AssemblyName", "AssemblyIdentity", "CatalogDigest");
        return xml;

        void Add(string name, ITaskItem[] items, params string[] metadata)
        {
            var group = xml.CreateElement(name);
            root.AppendChild(group);
            foreach (var item in items)
            {
                var entry = xml.CreateElement("Item");
                entry.SetAttribute("Path", FullPath(item.ItemSpec));
                var keys = name == "AdditionalFiles"
                    ? metadata.Concat(item.CloneCustomMetadata().Keys.Cast<string>()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(key => key, StringComparer.Ordinal)
                    : metadata.AsEnumerable();
                foreach (var key in keys)
                {
                    // AdditionalFiles can declare their own Path. Keep it separate from
                    // the physical input path and avoid changing the XML namespace.
                    if (name == "AdditionalFiles" && (key.Equals("Path", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("xmlns", StringComparison.OrdinalIgnoreCase)))
                    {
                        var custom = xml.CreateElement("Metadata");
                        custom.SetAttribute("Name", key);
                        custom.SetAttribute("Value", item.GetMetadata(key));
                        entry.AppendChild(custom);
                        continue;
                    }
                    var sourceKey = name is "Pages" or "ContextPages" ? key switch
                    {
                        "PhysicalTargetPath" => "WxsgPhysicalTargetPath",
                        "NamespaceOnly" => "WxsgNamespaceOnly",
                        _ => key
                    } : key;
                    var value = item.GetMetadata(sourceKey);
                    // MSBuild conditions consider "off" equal to "false".
                    // Use the same Boolean grammar as the compiler and editor.
                    if (name == "Pages" && key == "TypedXamlActiveBranches" && value.Length != 0 &&
                        !bool.TryParse(value, out _))
                        Log.LogError(null, "TX0304", null, null, 0, 0, 0, 0,
                            "TypedXamlActiveBranches on '{0}' must be true or false.", item.ItemSpec);
                    entry.SetAttribute(key, value);
                }
                group.AppendChild(entry);
            }
        }
    }

    // The compiler treats a wildcard anywhere in the comma-separated list as
    // peer-free. Avoid hashing the SDK generator directories in that case.
    private bool CheckSdkGenerators =>
        !string.IsNullOrWhiteSpace(SdkVersion) &&
        Version.TryParse(SdkVersion.Split('-', '+')[0], out var sdk) && sdk.Major is 10 or 11 &&
        !string.IsNullOrWhiteSpace(TargetFramework) &&
        (string.IsNullOrWhiteSpace(SkipGenerators) || !SkipGenerators.Split(',').Any(item => item.Trim() == "*"));

    private string InputSignature(XmlDocument manifest, NativeCompilerLaunch? launch,
        Dictionary<string, string> snapshotHashes, Dictionary<string, string> peerHashes, out NativeInputSignatures? fingerprints)
    {
        fingerprints = null;
        using var hash = SHA256.Create();
        // An empty publication forwards the declared parent context to WPF. The
        // temporary and final SDK compilers already track the actual file contents.
        if (launch is null)
            return HashText(hash, "native-empty-inputs-v1\n" + manifest.OuterXml);

        fingerprints = new NativeInputSignatures(manifest.DocumentElement!, launch.Identity);
        // The compiler does not load peer generators for a resource-only audit.
        // Keep their identities in the forwarded manifest for the real WPF build.
        var preparePeers = Pages.Length != 0;
        var taskAssembly = GetType().Assembly.Location;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { CompilerAssembly, launch.CompilerAssembly, taskAssembly };
        var stamped = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var snapshotPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projectText = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var contentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Walk the manifest once. The same file may be present in several groups,
        // so apply stamp requirements after collecting all project text paths.
        foreach (XmlElement group in manifest.DocumentElement!)
        {
            var category = fingerprints.AddSection(group);
            if (group.Name == "ReferencedResourcePages") continue;
            foreach (XmlElement item in group)
            {
                var path = item.GetAttribute("Path");
                fingerprints.Register(category, path);
                if (preparePeers || group.Name != "Analyzers") paths.Add(path);
                if (group.Name is "References" or "Analyzers") stamped.Add(path);
                if (group.Name == "References") contentPaths.Add(path);
                if (!HasSnapshot(group.Name)) continue;
                snapshotPaths.Add(path);
                if (group.Name != "AdditionalFiles") projectText.Add(path);
            }
        }
        projectText.ExceptWith(stamped);
        contentPaths.UnionWith(snapshotPaths);

        // A generator or dependency can be replaced without changing its timestamp
        // or length. Fingerprint the same DLL search paths as PeerAnalyzerAssemblyLoader.
        var analyzerPaths = Analyzers.Select(item => FullPath(item.ItemSpec)).ToArray();
        var fingerprintPeers = preparePeers && analyzerPaths.Length != 0 && (CheckSdkGenerators || analyzerPaths.Any(path =>
            string.Equals(Path.GetFileName(path), "CommunityToolkit.Mvvm.SourceGenerators.dll", StringComparison.OrdinalIgnoreCase)));
        if (fingerprintPeers)
            foreach (var path in analyzerPaths) peerHashes[path] = NativeInputFile.MissingSnapshot;

        // Keep both compiler directories and preserve any existing coverage of the
        // task's own directory when it also contains a declared analyzer.
        var taskFolder = Path.GetDirectoryName(taskAssembly);
        var analyzerFolders = new HashSet<string>(analyzerPaths.Select(path => Path.GetDirectoryName(path)!),
            StringComparer.OrdinalIgnoreCase);
        foreach (var folder in analyzerFolders.Where(folder => preparePeers || string.Equals(folder, taskFolder, StringComparison.OrdinalIgnoreCase))
                     .Append(Path.GetDirectoryName(CompilerAssembly)!)
                     .Append(Path.GetDirectoryName(launch.CompilerAssembly)!)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            var analyzerFolder = analyzerFolders.Contains(folder);
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var ext = Path.GetExtension(file);
                if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(file);
                    if (fingerprintPeers && ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        // Host assemblies can satisfy a peer dependency before directory probing.
                        contentPaths.Add(file);
                        if (analyzerFolder) peerHashes[file] = NativeInputFile.MissingSnapshot;
                    }
                    projectText.Remove(file);
                }
            }
        }
        contentPaths.UnionWith(peerHashes.Keys);
        var projectConfig = Path.Combine(ProjectDirectory, "xaml-sourcegen.config.json");
        fingerprints.Configuration(projectConfig);
        paths.Add(projectConfig);
        // Project text inputs and reference assemblies can change without changing file length or timestamp.
        contentPaths.Add(projectConfig);
        if (!string.IsNullOrWhiteSpace(RuleSet))
        {
            var ruleSetPath = FullPath(RuleSet);
            fingerprints.Configuration(ruleSetPath);
            paths.Add(ruleSetPath);
            contentPaths.Add(ruleSetPath);
        }

        // Page order, paths and metadata are shared. Only the contents of a selected page
        // may vary independently, and the compiler must also prove its semantic context.
        var selected = new HashSet<string>(Pages.Select(page => FullPath(page.ItemSpec)), StringComparer.OrdinalIgnoreCase);
        // Workers only read the captured metadata and existing snapshots. Fold the
        // results in the original sorted order after all parallel reads have joined.
        (string Path, string Metadata, string? Digest) ReadSignature(string path)
        {
            ThrowIfCancelled();
            // A save can change only the timestamp. The manifest retains paths and item
            // metadata, and the digest identifies even an empty file distinctly from a missing one.
            // Uncached project text needs only its bytes. Opening it also establishes
            // existence, so skip a separate metadata probe on every unchanged build.
            if (projectText.Contains(path) && !snapshotHashes.ContainsKey(path))
            {
                try
                {
                    using var input = NativeInputFile.OpenRead(path);
                    return (path, "sha256", NativeFileBatch.Hash(input));
                }
                catch (Exception error) when ((error is IOException or UnauthorizedAccessException) && !File.Exists(path))
                {
                    return (path, NativeInputFile.MissingSnapshot, null);
                }
            }
            var metadata = FileSignature(path, projectText.Contains(path));
            if (!contentPaths.Contains(path) || metadata == NativeInputFile.MissingSnapshot)
                return (path, metadata, null);
            if (snapshotHashes.TryGetValue(path, out var cached)) return (path, metadata, cached);
            using var stream = NativeInputFile.OpenRead(path);
            return (path, metadata, NativeFileBatch.Hash(stream));
        }

        var orderedPaths = paths.ToArray();
        Array.Sort(orderedPaths, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, metadata, digest) in NativeFileBatch.Process(orderedPaths, ReadSignature))
        {
            fingerprints.Add(path, metadata, digest, selected.Contains(path));
            if (snapshotPaths.Contains(path)) snapshotHashes[path] = digest ?? NativeInputFile.MissingSnapshot;
            if (peerHashes.ContainsKey(path)) peerHashes[path] = digest ?? NativeInputFile.MissingSnapshot;
        }
        return fingerprints.Finish(hash);
    }

    private static string HashText(SHA256 hash, string text) =>
        BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", string.Empty);

    private static string FileSignature(string path, bool contentOnly)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return NativeInputFile.MissingSnapshot;
        if (contentOnly) return "sha256";
        return info.Length.ToString(CultureInfo.InvariantCulture) + "|" +
            info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
    }

    private void ValidateSelection(XmlDocument candidate)
    {
        var remaining = new HashSet<string>(Pages.Select(page => FullPath(page.ItemSpec)), StringComparer.OrdinalIgnoreCase);
        foreach (XmlElement entry in candidate.SelectNodes("/NativeOutputs/Page | /NativeOutputs/Reuse")!)
            if (!remaining.Remove(FullPath(entry.GetAttribute("OriginalPath"))))
                throw new InvalidOperationException("Native output does not match a selected original Page.");
        if (remaining.Count != 0) throw new InvalidOperationException("Native output omitted a selected Page.");
    }

    // ReadCurrentForOwner and Prepare both verify the complete file set, confined paths,
    // sizes, timestamps and hashes. Do not re-open or re-stat the same paths per item.
    private void SetOutputs(NativePublication publication)
    {
        var originals = new Dictionary<string, Queue<ITaskItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Pages)
        {
            var full = FullPath(item.ItemSpec);
            if (!originals.TryGetValue(full, out var queue))
                originals.Add(full, queue = new Queue<ITaskItem>());
            queue.Enqueue(item);
        }
        var pages = new List<ITaskItem>(Pages.Length);
        var sources = new List<ITaskItem>();
        var formats = new List<ITaskItem>();
        foreach (var entry in publication.Outputs)
        {
            if (entry.Name == "Source")
            {
                sources.Add(new TaskItem(entry.GetAttribute("Path")));
                continue;
            }
            var original = FullPath(entry.GetAttribute("OriginalPath"));
            if (!originals.TryGetValue(original, out var queue) || queue.Count == 0)
                throw new InvalidOperationException("Native output does not match a selected original Page.");
            var input = queue.Dequeue();
            if (queue.Count == 0) originals.Remove(original);
            var item = new TaskItem(entry.GetAttribute("Path"));
            input.CopyMetadataTo(item);
            item.SetMetadata("WxsgOriginalPath", original);
            item.SetMetadata("TargetPath", input.GetMetadata("WxsgOriginalTargetPath"));
            item.SetMetadata("Link", input.GetMetadata("WxsgPhysicalTargetPath"));
            item.SetMetadata("SourceItemGroup", input.GetMetadata("SourceItemGroup"));
            pages.Add(item);
            // Format contracts live with their page in the publication, including
            // when only .resx files changed and Native reused the existing page.
            foreach (XmlNode child in entry.ChildNodes)
            {
                if (child is not XmlElement { Name: "LocFormat" } format) continue;
                ITaskItem2 contract = new TaskItem(entry.GetAttribute("Path"));
                contract.SetMetadataValueLiteral("BaseName", format.GetAttribute("BaseName"));
                contract.SetMetadataValueLiteral("ResourceKey", format.GetAttribute("Key"));
                contract.SetMetadataValueLiteral("Arguments", format.GetAttribute("Arguments"));
                formats.Add(contract);
            }
        }
        if (originals.Count != 0) throw new InvalidOperationException("Native output omitted a selected Page.");
        PreparedPages = pages.ToArray();
        GeneratedSources = sources.ToArray();
        LocalizedFormats = formats.ToArray();
        ContextSources = new ITaskItem[] { new TaskItem(publication.ContextPath) };
        WrittenFiles = publication.Files.Select(path => (ITaskItem)new TaskItem(path)).ToArray();
    }

    private bool RunCompiler(NativeCompilerLaunch launch, string inputsPath, string candidateDirectory,
        List<BuildWarningEventArgs> warnings, string? automaticScope, NativeBuildProfile? profile)
    {
        const int maxErrorDetailLength = 8192;
        var errorDetail = new StringBuilder();
        var detailTruncated = false;
        void OnLine(string line, bool isError)
        {
            if (TryLogDiagnostic(line, warnings) || string.IsNullOrWhiteSpace(line)) return;
            Log.LogMessage(MessageImportance.Normal, "{0}", line);
            if (!isError || detailTruncated) return;
            if (errorDetail.Length == maxErrorDetailLength)
            {
                detailTruncated = true;
                return;
            }

            if (errorDetail.Length > 0) errorDetail.Append('\n');
            var count = Math.Min(line.Length, maxErrorDetailLength - errorDetail.Length);
            errorDetail.Append(line, 0, count);
            detailTruncated = count < line.Length;
        }

        // Process lifetime is independent of the publication cache. Only run when
        // preparation already needs a new candidate, never for an unchanged build.
        var exitCode = ReuseCompilerProcess || automaticScope != null
            ? launch.RunReusablePreparation(ProjectDirectory, TimeoutSeconds, ThrowIfCancelled, OnLine,
                inputsPath, candidateDirectory, message => Log.LogMessage(MessageImportance.Normal, "{0}", message), automaticScope,
                profile is null ? null : profile.Worker)
            : launch.RunPreparation(ProjectDirectory, TimeoutSeconds, ThrowIfCancelled, OnLine, inputsPath, candidateDirectory);
        if (exitCode == 0) return !Log.HasLoggedErrors;
        if (errorDetail.Length > 0)
            Log.LogWarning(null, "TX0306", null, null, 0, 0, 0, 0,
                "Native compiler standard error (exit code {0}): {1}{2}", exitCode, errorDetail,
                detailTruncated ? " [output truncated]" : "");
        if (!Log.HasLoggedErrors)
            Log.LogError(null, "TX0306", null, null, 0, 0, 0, 0,
                "Native preparation failed with exit code {0}.", exitCode);
        return false;
    }

    private bool TryLogDiagnostic(string line, List<BuildWarningEventArgs> warnings)
    {
        var match = DiagnosticLine.Match(line);
        var endLine = 0;
        var endColumn = 0;
        if (!match.Success || !TryParseCoordinate("line", out var row) || !TryParseCoordinate("column", out var column) ||
            match.Groups["endLine"].Success && (match.Groups["severity"].Value != "error" && match.Groups["code"].Value is not ("TX0241" or "TX0246" or "TX0247") ||
                !TryParseCoordinate("endLine", out endLine) || !TryParseCoordinate("endColumn", out endColumn)))
            return false;
        var file = match.Groups["file"].Value;
        var code = match.Groups["code"].Value;
        var message = match.Groups["message"].Value;
        if (match.Groups["severity"].Value == "error")
            Log.LogError(null, code, null, file, row, column, endLine, endColumn, "{0}", message);
        else
        {
            warnings.Add(new BuildWarningEventArgs(null, code, file, row, column, endLine, endColumn, message, null, null));
            LogPreparationWarning(code, file, row, column, endLine, endColumn, message);
        }
        return true;

        bool TryParseCoordinate(string group, out int value) =>
            int.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static void RecordWarnings(XmlDocument document, IEnumerable<BuildWarningEventArgs> warnings)
    {
        foreach (var warning in warnings)
        {
            var element = document.CreateElement("Warning");
            element.SetAttribute("Code", warning.Code!);
            element.SetAttribute("File", warning.File);
            element.SetAttribute("Line", warning.LineNumber.ToString(CultureInfo.InvariantCulture));
            element.SetAttribute("Column", warning.ColumnNumber.ToString(CultureInfo.InvariantCulture));
            if (warning.EndLineNumber > 0)
            {
                element.SetAttribute("EndLine", warning.EndLineNumber.ToString(CultureInfo.InvariantCulture));
                element.SetAttribute("EndColumn", warning.EndColumnNumber.ToString(CultureInfo.InvariantCulture));
            }
            element.InnerText = warning.Message ?? string.Empty;
            document.DocumentElement!.AppendChild(element);
        }
    }

    // Copy only decisions for pages the compiler actually reused, after proving
    // the input hash and binding context. Never replay stale spans on edited pages.
    private List<NativeWarning> RetainCoverage(NativePublication prior, XmlDocument candidate, XmlNodeList reused)
    {
        var paths = new HashSet<string>(reused.Cast<XmlElement>().Select(item => item.GetAttribute("OriginalPath")),
            StringComparer.OrdinalIgnoreCase);
        var retained = new List<NativeWarning>();
        foreach (var report in prior.Warnings)
        {
            if (report.Entry.GetAttribute("Code") != "TX0241" || !paths.Contains(report.Entry.GetAttribute("File"))) continue;
            candidate.DocumentElement!.AppendChild(candidate.ImportNode(report.Entry, deep: true));
            retained.Add(report);
        }
        return retained;
    }

    private void ReplayWarning(NativeWarning warning) =>
        LogPreparationWarning(warning.Entry.GetAttribute("Code"), warning.Entry.GetAttribute("File"),
            warning.Line, warning.Column, warning.EndLine, warning.EndColumn, warning.Entry.InnerText);

    private void LogPreparationWarning(string code, string file, int line, int column, int endLine, int endColumn, string message)
    {
        // Apply the current MSBuild command-line warning policy before publishing.
        if (string.Equals(code, "TX0241", StringComparison.Ordinal))
            Log.LogMessage(null, code, null, file, line, column, endLine, endColumn, MessageImportance.High, "{0}", message);
        else if (BuildEngine is IBuildEngine8 engine && engine.ShouldTreatWarningAsError(code))
            Log.LogError(null, code, null, file, line, column, endLine, endColumn, "{0}", message);
        else
            Log.LogWarning(null, code, null, file, line, column, endLine, endColumn, "{0}", message);
    }

    private void ThrowIfCancelled()
    {
        lock (gate)
            if (cancelled) throw new OperationCanceledException("Native preparation was canceled.");
    }

    public void Cancel()
    {
        lock (gate) cancelled = true;
    }

    private string FullPath(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(ProjectDirectory, path));
    private static XmlDocument LoadXml(string path)
    {
        var xml = new XmlDocument { XmlResolver = null };
        // This is a local candidate path, including any literal URI characters.
        using var file = File.OpenRead(path);
        using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        xml.Load(reader);
        return xml;
    }
}
