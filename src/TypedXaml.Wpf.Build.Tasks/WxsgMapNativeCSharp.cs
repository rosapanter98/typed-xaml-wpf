using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Applies reversible diagnostic directives to stock WPF generated C#.</summary>
public sealed class WxsgMapNativeCSharp : Microsoft.Build.Utilities.Task, ICancelableTask
{
    public ITaskItem[] GeneratedCodeFiles { get; set; } = Array.Empty<ITaskItem>();
    [Required] public string ProjectDirectory { get; set; } = "";
    [Required] public string IntermediateDirectory { get; set; } = "";
    public string CompilerAssembly { get; set; } = "";
    public string ReadyToRunCompilerAssembly { get; set; } = "";
    public string DotNetHostPath { get; set; } = "";
    public string ReadyToRun { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
    public string LangVersion { get; set; } = "";
    public string DefineConstants { get; set; } = "";
    public bool Enabled { get; set; } = true;
    [Output] public bool MappingSkipped { get; set; }
    [Output] public bool UsedReadyToRun { get; set; }
    [Output] public string ResolvedCompilerAssembly { get; set; } = "";
    [Output] public string ResolvedDotNetHost { get; set; } = "";
    [Output] public bool HelperInvoked { get; set; }
    [Output] public int MappedFiles { get; set; }
    [Output] public int MappedHookups { get; set; }
    [Output] public ITaskItem[] WrittenFiles { get; set; } = Array.Empty<ITaskItem>();

    private readonly object gate = new();
    private bool cancelled;

    public override bool Execute()
    {
        NativePublicationStore? store = null;
        string? staging = null;
        var temporaryFiles = new List<string>();
        try
        {
            if (TimeoutSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(TimeoutSeconds), "TypedXamlMappingTimeoutSeconds must be a positive number of seconds.");
            ProjectDirectory = Path.GetFullPath(ProjectDirectory);
            IntermediateDirectory = FullPath(IntermediateDirectory);
            var launch = NativeCompilerLaunch.Resolve(
                CompilerAssembly.Length == 0 ? "" : FullPath(CompilerAssembly),
                ReadyToRunCompilerAssembly.Length == 0 ? "" : FullPath(ReadyToRunCompilerAssembly),
                DotNetHostPath, ReadyToRun, deferIdentity: true);
            UsedReadyToRun = launch.UsedReadyToRun;
            ResolvedCompilerAssembly = launch.CompilerAssembly;
            ResolvedDotNetHost = launch.Executable;
            var paths = GeneratedCodeFiles.Select(item => FullPath(item.ItemSpec))
                .Where(path => path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var files = NativeFileBatch.Process(paths, path => SourceFile.Read(path)).ToArray();
            if (files.Length == 0) { MappingSkipped = true; return true; }

            var plans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var candidates = new List<(SourceFile File, string Pristine, string? PriorIdentity)>();
            foreach (var file in files)
            {
                var pristine = NativeCSharpLineEdits.Restore(file.Text, out var priorIdentity);
                if (Enabled && HasHookupShape(pristine))
                    candidates.Add((file, pristine, priorIdentity));
                else if (pristine != file.Text)
                    plans.Add(file.Path, pristine);
            }

            // A stale or malformed marker must still be restored or diagnosed, even with
            // mapping disabled. With no candidate or restoration there is nothing to install.
            if (candidates.Count == 0 && plans.Count == 0)
            {
                ThrowIfCancelled();
                MappingSkipped = true;
                Log.LogMessage(MessageImportance.Low, "WXSG native C# line maps restored 0 generated files.");
                return true;
            }

            store = new NativePublicationStore(IntermediateDirectory);
            var publication = candidates.Count != 0 ? store.ReadCurrent() : null;
            var generatedNames = new HashSet<string>(candidates.Select(candidate => Path.GetFileName(candidate.File.Path)),
                StringComparer.OrdinalIgnoreCase);
            var pages = CapturePages(publication, generatedNames);
            // The mapper only considers pages with a matching generated filename.
            // Keep every match in the fingerprint so an ambiguous name still invalidates it.
            var groups = pages.DocumentElement!.ChildNodes.Cast<XmlElement>()
                .ToLookup(page => GeneratedFileName(page.GetAttribute("PreparedPath")), StringComparer.OrdinalIgnoreCase);
            var canMap = pages.DocumentElement.HasChildNodes;
            var toolPath = launch.CompilerAssembly;
            var toolContext = canMap ? HashText("native-csharp-lines-v2\n" + LangVersion + "\n" + DefineConstants + "\n"
                + GetType().Assembly.ManifestModule.ModuleVersionId + "\n"
                + launch.Identity) : string.Empty;
            var contexts = groups.ToDictionary(group => group.Key,
                group => HashText(toolContext + "\n" + string.Concat(group.Select(page => page.OuterXml))),
                StringComparer.OrdinalIgnoreCase);
            XmlElement? sources = null;
            XmlElement? requestedPages = null;
            var pending = new Dictionary<string, SourceFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, pristine, priorIdentity) in candidates)
            {
                var name = Path.GetFileName(file.Path);
                // Restore also removes a negative stamp from an earlier compiler.
                // Keep the same generated bytes as a clean build in that case.
                if (!contexts.TryGetValue(name, out var context) ||
                    NativeCSharpLineEdits.HasUnsupportedImports(pristine, groups[name].Count() == 1))
                {
                    if (pristine != file.Text) plans.Add(file.Path, pristine);
                    continue;
                }
                var identity = NativeCSharpLineEdits.ComputeIdentity(context, pristine);
                if (priorIdentity == identity) continue;
                sources ??= CreateRequestSources(out requestedPages);
                var source = sources.OwnerDocument!.CreateElement("Source");
                source.SetAttribute("Path", file.Path);
                source.SetAttribute("SHA256", file.SHA256);
                source.SetAttribute("Context", context);
                source.SetAttribute("Identity", identity);
                source.SetAttribute("Text", Encode(pristine));
                sources.AppendChild(source);
                pending.Add(file.Path, file);
            }
            var mappingFailed = false;
            if (sources is not null)
            {
                try
                {
                    if (!File.Exists(toolPath)) throw new IOException("The packaged Native compiler is missing.");
                    staging = store.NewStagingDirectory();
                    var input = Path.Combine(staging, "csharp-lines.inputs.xml");
                    var output = Path.Combine(staging, "csharp-lines.outputs.xml");
                    store.CheckPrivatePath(input);
                    store.CheckPrivatePath(output);
                    // Recheck all local snapshots below, but send only the groups the helper needs.
                    var names = new HashSet<string>(pending.Keys.Select(path => Path.GetFileName(path)), StringComparer.OrdinalIgnoreCase);
                    foreach (XmlElement page in pages.DocumentElement.ChildNodes)
                        if (names.Contains(GeneratedFileName(page.GetAttribute("PreparedPath"))))
                            requestedPages!.AppendChild(sources.OwnerDocument!.ImportNode(page, true));
                    sources.OwnerDocument!.Save(input);
                    RunHelper(launch, input, output);
                    ReadMappings(input, output, contexts, pending, plans);
                }
                catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException or
                    XmlException or FormatException or DecoderFallbackException or InvalidDataException or System.ComponentModel.Win32Exception)
                {
                    mappingFailed = true;
                    Log.LogWarning(null, "TX0311", null, null, 0, 0, 0, 0,
                        "Native generated C# mapping was skipped for the affected files. {0}", error.Message);
                    // No authored line maps are accepted without a validated helper response.
                    foreach (var (file, pristine, _) in candidates)
                        if (pristine != file.Text) plans[file.Path] = pristine;
                }
            }

            // Stock diagnostics use the prepared snapshot. Authored bytes are needed only when keeping line maps.
            foreach (XmlElement page in pages.DocumentElement!.ChildNodes)
                if ((!mappingFailed &&
                     Hash(NativeInputFile.ReadAllBytes(page.GetAttribute("OriginalPath"))) != page.GetAttribute("OriginalByteSHA256"))
                    || HashFile(page.GetAttribute("PreparedPath")) != page.GetAttribute("PreparedByteSHA256"))
                    throw new IOException("Native XAML changed during generated C# line mapping.");
            if (publication != null && store.ReadCurrent()?.RecordPath != publication.RecordPath)
                throw new IOException("Native publication changed during generated C# line mapping.");
            var stagedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                if (!plans.TryGetValue(file.Path, out var updated)) continue;
                var temporary = file.Path + ".wxsg-lines-" + Guid.NewGuid().ToString("N") + ".tmp";
                temporaryFiles.Add(temporary);
                stagedFiles.Add(file.Path, temporary);
                File.WriteAllBytes(temporary, file.GetBytes(updated));
            }
            lock (gate)
            {
                if (cancelled) return false;
                // Validate the complete source set before installing the already validated plans.
                foreach (var file in files)
                    if (HashFile(file.Path) != file.SHA256)
                        throw new IOException("Stock generated C# changed during Native line mapping.");
                foreach (var pair in plans)
                    File.Replace(stagedFiles[pair.Key], pair.Key, null);
            }
            MappedFiles = plans.Count;
            WrittenFiles = plans.Keys.Select(path => (ITaskItem)new TaskItem(path)).ToArray();
            MappingSkipped = mappingFailed || !HelperInvoked && plans.Count == 0;
            Log.LogMessage(MessageImportance.Low, !canMap || mappingFailed
                ? "WXSG native C# line maps restored {0} generated files."
                : MappingSkipped
                    ? "WXSG native C# line maps are unchanged; reused {0} generated files (no helper)."
                    : "WXSG native C# line maps updated {0} generated files.",
                canMap && MappingSkipped && !mappingFailed ? files.Length : plans.Count);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException
                   or ArgumentException or InvalidDataException or InvalidOperationException or FormatException
                   or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            Log.LogError(null, "TX0311", null, null, 0, 0, 0, 0,
                "Cannot maintain Native generated C# diagnostic mappings: {0}", error.Message);
            return false;
        }
        finally
        {
            foreach (var path in temporaryFiles)
            {
                try { if (File.Exists(path)) File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (store != null && staging != null)
            {
                try { store.RemoveStagingDirectory(staging); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                { Log.LogMessage(MessageImportance.Low, "Native C# mapping staging cleanup: {0}", error.Message); }
            }
        }
    }

    private XmlElement CreateRequestSources(out XmlElement pages)
    {
        var request = new XmlDocument { XmlResolver = null };
        var root = request.CreateElement("NativeCSharpLines");
        request.AppendChild(root);
        root.SetAttribute("Version", "2");
        root.SetAttribute("IntermediateDirectory", IntermediateDirectory);
        root.SetAttribute("ProjectDirectory", ProjectDirectory);
        root.SetAttribute("LangVersion", LangVersion);
        root.SetAttribute("DefineConstants", DefineConstants);
        pages = request.CreateElement("Pages");
        root.AppendChild(pages);
        var sources = request.CreateElement("Sources");
        root.AppendChild(sources);
        return sources;
    }

    internal static bool HasHookupShape(string text) =>
        text.IndexOf("IComponentConnector.Connect(", StringComparison.Ordinal) >= 0 &&
        text.IndexOf("RoutedEventHandler(this.", StringComparison.Ordinal) >= 0;

    private static string GeneratedFileName(string preparedPath) =>
        Path.GetFileNameWithoutExtension(preparedPath) + ".g.cs";

    private static XmlDocument CapturePages(NativePublication? publication, HashSet<string> generatedNames)
    {
        var document = new XmlDocument { XmlResolver = null };
        document.AppendChild(document.CreateElement("Pages"));
        if (publication == null) return document;
        foreach (XmlElement original in publication.Document.SelectNodes("/NativeOutputs/Page")!
                     .Cast<XmlElement>().OrderBy(page => page.GetAttribute("OriginalPath"), StringComparer.OrdinalIgnoreCase))
        {
            var preparedPath = original.GetAttribute("Path");
            if (original.GetAttribute("CSharpEventProof").Length == 0 ||
                !generatedNames.Contains(GeneratedFileName(preparedPath))) continue;

            var source = SourceFile.Read(original.GetAttribute("OriginalPath"), isAuthored: true);
            var prepared = SourceFile.Read(preparedPath);
            var page = document.CreateElement("Page");
            foreach (var name in new[] { "OriginalPath", "SourceMap", "CSharpEventProof" })
                page.SetAttribute(name, original.GetAttribute(name));
            page.SetAttribute("PreparedPath", prepared.Path);
            page.SetAttribute("OriginalByteSHA256", source.SHA256);
            page.SetAttribute("PreparedByteSHA256", prepared.SHA256);
            page.SetAttribute("OriginalText", Encode(source.Text));
            page.SetAttribute("PreparedText", Encode(prepared.Text));
            document.DocumentElement!.AppendChild(page);
        }
        return document;
    }

    private void ReadMappings(string input, string output, Dictionary<string, string> contexts,
        Dictionary<string, SourceFile> pending, Dictionary<string, string> plans)
    {
        if (!File.Exists(output) || new FileInfo(output).Length > 64L * 1024 * 1024)
            throw new InvalidDataException("The Native C# line-map response is missing or too large.");
        var response = LoadXml(output);
        var root = response.DocumentElement;
        if (root?.Name != "NativeCSharpLines" || root.GetAttribute("Version") != "2"
            || root.GetAttribute("RequestSHA256") != HashFile(input))
            throw new InvalidDataException("The Native C# line-map response does not match its request.");

        var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hookups = 0;
        foreach (XmlElement source in root.SelectNodes("Source")!)
        {
            var path = source.GetAttribute("Path");
            if (!pending.TryGetValue(path, out var file) || mapped.ContainsKey(path) ||
                source.GetAttribute("SHA256") != file.SHA256)
                throw new InvalidDataException("Unexpected generated C# response source.");
            var after = Decode(source.GetAttribute("Text"));
            var pristine = NativeCSharpLineEdits.Restore(file.Text, out _);
            var identity = NativeCSharpLineEdits.ComputeIdentity(contexts[Path.GetFileName(path)], pristine);
            var restored = NativeCSharpLineEdits.Restore(after, out var returnedIdentity);
            if (source.GetAttribute("Identity") != identity || restored != pristine ||
                (returnedIdentity != null && returnedIdentity != identity))
                throw new InvalidDataException("Native line mapping changed generated C# outside its current reversible directive slots.");
            if (!int.TryParse(source.GetAttribute("MappedHookups"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var count) || count < 0)
                throw new InvalidDataException("Invalid Native C# hookup count.");
            hookups += count;
            mapped.Add(path, after);
        }
        if (mapped.Count != pending.Count) throw new InvalidDataException("Incomplete Native C# line-map response.");
        foreach (var pair in mapped)
            if (pair.Value != pending[pair.Key].Text) plans.Add(pair.Key, pair.Value);
        MappedHookups = hookups;
    }

    private void RunHelper(NativeCompilerLaunch launch, string input, string output)
    {
        var details = new StringBuilder();
        HelperInvoked = true;
        var exitCode = launch.Run(ProjectDirectory, TimeoutSeconds, ThrowIfCancelled, line =>
        {
            var remaining = 8192 - details.Length;
            if (remaining > 0) details.AppendLine(line.Substring(0, Math.Min(line.Length, remaining)));
        }, "--map-csharp-lines", input, output);
        if (exitCode != 0)
            throw new IOException("Native generated C# mapping failed with exit code " +
                exitCode.ToString(CultureInfo.InvariantCulture) + ". " + details.ToString().Trim());
    }

    private void ThrowIfCancelled()
    {
        lock (gate)
            if (cancelled) throw new OperationCanceledException("Native generated C# mapping was canceled.");
    }

    public void Cancel()
    {
        lock (gate) cancelled = true;
    }

    private string FullPath(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(ProjectDirectory, path));
    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
    private static string Decode(string text) => new UTF8Encoding(false, true).GetString(Convert.FromBase64String(text));
    private static string HashText(string text) => Hash(Encoding.UTF8.GetBytes(text));
    private static string HashFile(string path) => Hash(File.ReadAllBytes(path));
    private static string Hash(byte[] bytes)
    {
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
    }
    private static XmlDocument LoadXml(string path)
    {
        var document = new XmlDocument { XmlResolver = null };
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 });
        document.Load(reader);
        return document;
    }

    private sealed class SourceFile
    {
        private SourceFile(string path, byte[] bytes, string text, Encoding encoding, byte[] preamble)
        { Path = path; SHA256 = Hash(bytes); Text = text; this.encoding = encoding; this.preamble = preamble; }
        internal string Path { get; }
        internal string SHA256 { get; }
        internal string Text { get; }
        private readonly Encoding encoding;
        private readonly byte[] preamble;
        internal static SourceFile Read(string path, bool isAuthored = false)
        {
            var bytes = isAuthored ? NativeInputFile.ReadAllBytes(path) : File.ReadAllBytes(path);
            using var reader = new StreamReader(new MemoryStream(bytes),
                (isAuthored ? NativeInputFile.DeclaredEncoding(bytes, bytes.Length) : null) ?? new UTF8Encoding(false, true), true);
            var text = reader.ReadToEnd();
            var encoding = reader.CurrentEncoding;
            var signature = encoding.GetPreamble();
            var preamble = signature.Length != 0 && bytes.Take(signature.Length).SequenceEqual(signature) ? signature : Array.Empty<byte>();
            return new SourceFile(path, bytes, text, encoding, preamble);
        }
        internal byte[] GetBytes(string text) => preamble.Concat(encoding.GetBytes(text)).ToArray();
    }
}
