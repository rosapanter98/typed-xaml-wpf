using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Runs isolated native binding preparation with the actual project compilation inputs.</summary>
public sealed class WxsgPrepareNativeXaml : Microsoft.Build.Utilities.Task, ICancelableTask
{
    [Required] public ITaskItem[] Pages { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] ContextPages { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Sources { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] References { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Analyzers { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] AdditionalFiles { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] AnalyzerConfigs { get; set; } = Array.Empty<ITaskItem>();
    [Required] public string CompilerAssembly { get; set; } = string.Empty;
    public string ReadyToRunCompilerAssembly { get; set; } = string.Empty;
    public string DotNetHostPath { get; set; } = string.Empty;
    public string ReadyToRun { get; set; } = string.Empty;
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
    [Output] public ITaskItem[] ContextSources { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] WrittenFiles { get; set; } = Array.Empty<ITaskItem>();
    [Output] public bool PreparationSkipped { get; set; }
    [Output] public bool UsedReadyToRun { get; set; }
    [Output] public string ResolvedCompilerAssembly { get; set; } = string.Empty;
    [Output] public string ResolvedDotNetHost { get; set; } = string.Empty;

    private readonly object gate = new();
    private Process? process;
    private bool cancelled;
    private static readonly Regex DiagnosticLine = new(
        @"^(.*)\((\d+),(\d+)\): (error|warning) ([^:]+): (.*)$", RegexOptions.CultureInvariant);

    public override bool Execute()
    {
        NativePublicationStore? store = null;
        string? staging = null;
        try
        {
            ProjectDirectory = Path.GetFullPath(ProjectDirectory);
            IntermediateDirectory = FullPath(IntermediateDirectory);
            CompilerAssembly = FullPath(CompilerAssembly);
            if (Pages.Length != 0 && !File.Exists(CompilerAssembly))
            {
                Log.LogError(null, "WXSG0304", null, null, 0, 0, 0, 0,
                    "Native WXSG compiler host was not found: {0}", CompilerAssembly);
                return false;
            }
            var launch = NativeCompilerLaunch.Resolve(CompilerAssembly,
                ReadyToRunCompilerAssembly.Length == 0 ? "" : FullPath(ReadyToRunCompilerAssembly),
                DotNetHostPath, ReadyToRun);
            UsedReadyToRun = launch.UsedReadyToRun;
            ResolvedCompilerAssembly = launch.CompilerAssembly;
            ResolvedDotNetHost = launch.Executable;
            store = new NativePublicationStore(IntermediateDirectory);
            var manifest = CreateManifest();
            var signature = InputSignature(manifest, launch);
            NativePublication? publication;
            using (store.AcquireMutation(ThrowIfCancelled))
            {
                store.ValidateOwner(manifest);
                publication = store.ReadCurrent();
                PreparationSkipped = publication?.InputSignature == signature;
                if (PreparationSkipped)
                {
                    ReadOutputs(publication!.Document, store.ContentRoot);
                    ContextSources = new ITaskItem[] { new TaskItem(publication.ContextPath) };
                    WrittenFiles = publication.Files.Select(path => (ITaskItem)new TaskItem(path)).ToArray();
                }
            }
            if (!PreparationSkipped)
            {
                staging = store.NewStagingDirectory();
                var inputs = Path.Combine(staging, NativeTemporaryContext.ManifestFileName);
                var candidateRoot = Path.Combine(staging, "candidate");
                WriteIfChanged(inputs, manifest.OuterXml);
                XmlDocument candidate;
                if (Pages.Length == 0)
                {
                    candidate = new XmlDocument { XmlResolver = null };
                    candidate.LoadXml("<NativeOutputs />");
                }
                else
                {
                    if (!RunCompiler(launch, inputs, candidateRoot)) return false;
                    candidate = LoadXml(Path.Combine(candidateRoot, "outputs.xml"));
                }
                // Validate all selected ownership/return metadata before committing.
                ReadOutputs(candidate, candidateRoot);
                using var mutation = store.AcquireMutation(ThrowIfCancelled);
                publication = store.Prepare(manifest, signature, candidate, candidateRoot, staging);
                ReadOutputs(publication.Document, store.ContentRoot);
                ContextSources = new ITaskItem[] { new TaskItem(publication.ContextPath) };
                WrittenFiles = publication.Files.Select(path => (ITaskItem)new TaskItem(path)).ToArray();
                var current = store.ReadCurrent();
                lock (gate)
                {
                    if (cancelled) return false;
                    if (current is not null && current.Document.OuterXml == publication.Document.OuterXml)
                        publication = current;
                    else
                        store.Commit(publication);
                }
                WrittenFiles = publication.Files.Select(path => (ITaskItem)new TaskItem(path)).ToArray();
            }
            Log.LogMessage(MessageImportance.Low, PreparationSkipped
                ? "WXSG native preparation is unchanged; reused {0} prepared pages."
                : "WXSG native preparation completed for {0} pages.", PreparedPages.Length);
            return !Log.HasLoggedErrors;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                   XmlException or ArgumentException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Log.LogErrorFromException(error, true);
            return false;
        }
        finally
        {
            if (staging is not null && store is not null)
            {
                try { store.RemoveStagingDirectory(staging); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Log.LogMessage(MessageImportance.Low, "Native private staging cleanup: {0}", error.Message);
                }
            }
        }
    }

    private XmlDocument CreateManifest()
    {
        var xml = new XmlDocument { XmlResolver = null };
        var root = xml.CreateElement("NativeCompilation");
        xml.AppendChild(root);
        foreach (var pair in new[]
        {
            ("SchemaVersion", "2"), ("ProjectName", ProjectName),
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
        Add("Sources", Sources);
        Add("References", References, "Aliases", "EmbedInteropTypes");
        Add("Analyzers", Analyzers);
        Add("AdditionalFiles", AdditionalFiles, "SourceItemGroup", "TargetPath");
        Add("AnalyzerConfigs", AnalyzerConfigs);
        Add("Pages", Pages, "TargetPath", "SourceItemGroup", "PhysicalTargetPath", "NamespaceOnly");
        Add("ContextPages", ContextPages, "TargetPath", "SourceItemGroup", "PhysicalTargetPath", "NamespaceOnly");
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
                    entry.SetAttribute(key, item.GetMetadata(key switch
                    {
                        "PhysicalTargetPath" => "WxsgPhysicalTargetPath",
                        "NamespaceOnly" => "WxsgNamespaceOnly",
                        _ => key
                    }));
                group.AppendChild(entry);
            }
        }
    }

    private string InputSignature(XmlDocument manifest, NativeCompilerLaunch launch)
    {
        var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase)
        { CompilerAssembly, launch.CompilerAssembly, GetType().Assembly.Location };
        foreach (XmlElement item in manifest.SelectNodes("/NativeCompilation/*/Item")!)
            paths.Add(item.GetAttribute("Path"));
        // Generator dependencies can change without changing the analyzer's own timestamp.
        foreach (var folder in Analyzers.Select(item => Path.GetDirectoryName(FullPath(item.ItemSpec))!)
                     .Append(Path.GetDirectoryName(CompilerAssembly)!)
                     .Append(Path.GetDirectoryName(launch.CompilerAssembly)!)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder))
                if (Path.GetExtension(file) is ".dll" or ".json" or ".exe") paths.Add(file);
        }
        var projectConfig = Path.Combine(ProjectDirectory, "xaml-sourcegen.config.json");
        paths.Add(projectConfig);
        // Project text inputs can change without changing file length or timestamp.
        var contentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { projectConfig };
        if (!string.IsNullOrWhiteSpace(RuleSet))
        {
            var ruleSetPath = FullPath(RuleSet);
            paths.Add(ruleSetPath);
            contentPaths.Add(ruleSetPath);
        }
        foreach (XmlElement item in manifest.SelectNodes(
                     "/NativeCompilation/Sources/Item | /NativeCompilation/Pages/Item | /NativeCompilation/ContextPages/Item | " +
                     "/NativeCompilation/AdditionalFiles/Item | /NativeCompilation/AnalyzerConfigs/Item")!)
            contentPaths.Add(item.GetAttribute("Path"));
        var text = new StringBuilder(manifest.OuterXml).Append('\n').Append(launch.Identity);
        using var hash = SHA256.Create();
        foreach (var path in paths)
        {
            var metadataSignature = FileSignature(path);
            text.Append('\n').Append(path).Append('|').Append(metadataSignature);
            if (metadataSignature == "missing" || !contentPaths.Contains(path)) continue;
            using var stream = File.OpenRead(path);
            text.Append('|').Append(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty));
        }
        return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()))).Replace("-", string.Empty);
    }

    private static string FileSignature(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length.ToString(CultureInfo.InvariantCulture) + "|" +
            info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) : "missing";
    }

    private void ReadOutputs(XmlDocument xml, string nativeRoot)
    {
        if (xml.DocumentElement?.Name != "NativeOutputs") throw new InvalidOperationException("Invalid native output manifest.");
        var originals = Pages.ToDictionary(item => FullPath(item.ItemSpec), StringComparer.OrdinalIgnoreCase);
        var pages = new List<ITaskItem>();
        var sources = new List<ITaskItem>();
        var files = new List<ITaskItem>();
        foreach (XmlElement entry in xml.SelectNodes("/NativeOutputs/Page")!)
        {
            var original = FullPath(entry.GetAttribute("OriginalPath"));
            if (!originals.TryGetValue(original, out var input))
                throw new InvalidOperationException("Native output does not match a selected original Page.");
            var item = new TaskItem(CheckedOutput(entry.GetAttribute("Path"), nativeRoot));
            input.CopyMetadataTo(item);
            item.SetMetadata("TargetPath", input.GetMetadata("WxsgOriginalTargetPath"));
            item.SetMetadata("Link", input.GetMetadata("WxsgPhysicalTargetPath"));
            item.SetMetadata("SourceItemGroup", input.GetMetadata("SourceItemGroup"));
            pages.Add(item);
            if (!originals.Remove(original)) throw new InvalidOperationException("Duplicate native output.");
        }
        if (originals.Count != 0) throw new InvalidOperationException("Native output omitted a selected Page.");
        foreach (XmlElement entry in xml.SelectNodes("/NativeOutputs/Source")!)
            sources.Add(new TaskItem(CheckedOutput(entry.GetAttribute("Path"), nativeRoot)));
        foreach (XmlElement entry in xml.SelectNodes("/NativeOutputs/File")!)
            files.Add(new TaskItem(CheckedOutput(entry.GetAttribute("Path"), nativeRoot)));
        PreparedPages = pages.ToArray();
        GeneratedSources = sources.ToArray();
        WrittenFiles = files.Concat(pages).Concat(sources).GroupBy(item => item.ItemSpec, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).ToArray();
    }

    private static string CheckedOutput(string path, string nativeRoot)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(nativeRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            throw new InvalidOperationException("Native output is missing or outside the intermediate native directory.");
        return full;
    }

    private bool RunCompiler(NativeCompilerLaunch launch, string inputsPath, string candidateDirectory)
    {
        var start = new ProcessStartInfo(launch.Executable, Quote(launch.CompilerAssembly) + " " + Quote(inputsPath) + " --candidate " + Quote(candidateDirectory))
        {
            WorkingDirectory = ProjectDirectory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        using var running = new Process { StartInfo = start };
        running.OutputDataReceived += (_, args) => LogLine(args.Data);
        running.ErrorDataReceived += (_, args) => LogLine(args.Data);
        lock (gate)
        {
            if (cancelled) return false;
            process = running;
            running.Start();
        }
        running.BeginOutputReadLine();
        running.BeginErrorReadLine();
        running.WaitForExit();
        lock (gate) process = null;
        if (running.ExitCode == 0 && !cancelled) return true;
        if (!cancelled && !Log.HasLoggedErrors)
            Log.LogError("Native WXSG preparation failed with exit code {0}.", running.ExitCode);
        return false;
    }

    private void LogLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var match = DiagnosticLine.Match(line);
        if (!match.Success) { Log.LogMessage(MessageImportance.Normal, "{0}", line); return; }
        var file = match.Groups[1].Value;
        var row = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var column = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        if (match.Groups[4].Value == "error")
            Log.LogError(null, match.Groups[5].Value, null, file, row, column, 0, 0, match.Groups[6].Value);
        else
            Log.LogWarning(null, match.Groups[5].Value, null, file, row, column, 0, 0, match.Groups[6].Value);
    }

    private void ThrowIfCancelled()
    {
        lock (gate)
            if (cancelled) throw new OperationCanceledException("Native preparation was canceled.");
    }

    public void Cancel()
    {
        lock (gate)
        {
            cancelled = true;
            try { if (process is { HasExited: false }) process.Kill(); }
            catch (InvalidOperationException) { }
        }
    }

    private string FullPath(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(ProjectDirectory, path));
    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
    private static XmlDocument LoadXml(string path)
    {
        var xml = new XmlDocument { XmlResolver = null };
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        xml.Load(reader);
        return xml;
    }
    private static void WriteIfChanged(string path, string value)
    {
        if (File.Exists(path) && File.ReadAllText(path) == value) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value, new UTF8Encoding(false));
    }
}
