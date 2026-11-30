using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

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
    private Process? process;
    private bool cancelled;

    public override bool Execute()
    {
        NativePublicationStore? store = null;
        string? staging = null;
        var temporaryFiles = new List<string>();
        try
        {
            ProjectDirectory = Path.GetFullPath(ProjectDirectory);
            IntermediateDirectory = FullPath(IntermediateDirectory);
            var launch = NativeCompilerLaunch.Resolve(
                CompilerAssembly.Length == 0 ? "" : FullPath(CompilerAssembly),
                ReadyToRunCompilerAssembly.Length == 0 ? "" : FullPath(ReadyToRunCompilerAssembly),
                DotNetHostPath, ReadyToRun);
            UsedReadyToRun = launch.UsedReadyToRun;
            ResolvedCompilerAssembly = launch.CompilerAssembly;
            ResolvedDotNetHost = launch.Executable;
            var files = GeneratedCodeFiles.Select(item => FullPath(item.ItemSpec))
                .Where(path => path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(SourceFile.Read).ToArray();
            if (files.Length == 0) { MappingSkipped = true; return true; }

            store = new NativePublicationStore(IntermediateDirectory);
            var publication = Enabled ? store.ReadCurrent() : null;
            var pages = CapturePages(publication);
            var canMap = Enabled && pages.DocumentElement!.ChildNodes.Cast<XmlElement>()
                .Any(page => page.GetAttribute("CSharpEventProof").Length != 0);
            var eligibleNames = new HashSet<string>(pages.DocumentElement!.ChildNodes.Cast<XmlElement>()
                .Where(page => page.GetAttribute("CSharpEventProof").Length != 0)
                .Select(page => Path.GetFileNameWithoutExtension(page.GetAttribute("PreparedPath")) + ".g.cs"),
                StringComparer.OrdinalIgnoreCase);
            var toolPath = launch.CompilerAssembly;
            var context = HashText("native-csharp-lines-v1\n" + LangVersion + "\n" + DefineConstants + "\n"
                + GetType().Assembly.ManifestModule.ModuleVersionId + "\n"
                + launch.Identity + "\n" + pages.OuterXml);
            var request = new XmlDocument { XmlResolver = null };
            var root = request.CreateElement("NativeCSharpLines");
            request.AppendChild(root);
            root.SetAttribute("Version", "1");
            root.SetAttribute("IntermediateDirectory", IntermediateDirectory);
            root.SetAttribute("ProjectDirectory", ProjectDirectory);
            root.SetAttribute("LangVersion", LangVersion);
            root.SetAttribute("DefineConstants", DefineConstants);
            root.SetAttribute("Context", context);
            root.AppendChild(request.ImportNode(pages.DocumentElement!, true));
            var sources = request.CreateElement("Sources");
            root.AppendChild(sources);
            var pending = new Dictionary<string, SourceFile>(StringComparer.OrdinalIgnoreCase);
            var plans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                var pristine = NativeCSharpLineEdits.Restore(file.Text, out var priorIdentity);
                var identity = NativeCSharpLineEdits.ComputeIdentity(context, pristine);
                if (!canMap || !eligibleNames.Contains(Path.GetFileName(file.Path)))
                {
                    if (pristine != file.Text) plans.Add(file.Path, pristine);
                    continue;
                }
                if (priorIdentity == identity) continue;
                if (pristine.IndexOf("IComponentConnector.Connect(", StringComparison.Ordinal) < 0
                    || pristine.IndexOf("RoutedEventHandler(this.", StringComparison.Ordinal) < 0)
                {
                    if (pristine != file.Text) plans.Add(file.Path, pristine);
                    continue;
                }
                var source = request.CreateElement("Source");
                source.SetAttribute("Path", file.Path);
                source.SetAttribute("SHA256", file.SHA256);
                source.SetAttribute("Identity", identity);
                source.SetAttribute("Text", Encode(pristine));
                sources.AppendChild(source);
                pending.Add(file.Path, file);
            }
            if (pending.Count != 0)
            {
                if (!File.Exists(toolPath)) throw new IOException("The packaged Native compiler is missing.");
                staging = store.NewStagingDirectory();
                var input = Path.Combine(staging, "csharp-lines.inputs.xml");
                var output = Path.Combine(staging, "csharp-lines.outputs.xml");
                store.CheckPrivatePath(input);
                store.CheckPrivatePath(output);
                request.Save(input);
                if (!RunHelper(launch, input, output)) return false;
                if (!File.Exists(output) || new FileInfo(output).Length > 64L * 1024 * 1024)
                    throw new InvalidDataException("The Native C# line-map response is missing or too large.");
                var response = LoadXml(output);
                var responseRoot = response.DocumentElement;
                if (responseRoot?.Name != "NativeCSharpLines" || responseRoot.GetAttribute("Version") != "1"
                    || responseRoot.GetAttribute("RequestSHA256") != HashFile(input))
                    throw new InvalidDataException("The Native C# line-map response does not match its request.");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (XmlElement source in responseRoot.SelectNodes("Source")!)
                {
                    var path = source.GetAttribute("Path");
                    if (!pending.TryGetValue(path, out var file) || !seen.Add(path)
                        || source.GetAttribute("SHA256") != file.SHA256)
                        throw new InvalidDataException("Unexpected generated C# response source.");
                    var after = Decode(source.GetAttribute("Text"));
                    var pristine = NativeCSharpLineEdits.Restore(file.Text, out _);
                    var identity = NativeCSharpLineEdits.ComputeIdentity(context, pristine);
                    var restored = NativeCSharpLineEdits.Restore(after, out var returnedIdentity);
                    if (source.GetAttribute("Identity") != identity || restored != pristine
                        || (returnedIdentity != null && returnedIdentity != identity))
                        throw new InvalidDataException("Native line mapping changed generated C# outside its current reversible directive slots.");
                    if (!int.TryParse(source.GetAttribute("MappedHookups"), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var count) || count < 0)
                        throw new InvalidDataException("Invalid Native C# hookup count.");
                    MappedHookups += count;
                    if (after != file.Text) plans.Add(path, after);
                }
                if (seen.Count != pending.Count) throw new InvalidDataException("Incomplete Native C# line-map response.");
            }

            // Current source/prepared snapshots must still match before any generated file is replaced.
            foreach (XmlElement page in pages.DocumentElement!.ChildNodes)
                if (HashFile(page.GetAttribute("OriginalPath")) != page.GetAttribute("OriginalByteSHA256")
                    || HashFile(page.GetAttribute("PreparedPath")) != page.GetAttribute("PreparedByteSHA256"))
                    throw new IOException("Native XAML changed during generated C# line mapping.");
            if (publication != null && store.ReadCurrent()?.RecordPath != publication.RecordPath)
                throw new IOException("Native publication changed during generated C# line mapping.");
            var stagedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in plans)
            {
                var file = files.Single(source => string.Equals(source.Path, pair.Key, StringComparison.OrdinalIgnoreCase));
                var temporary = file.Path + ".wxsg-lines-" + Guid.NewGuid().ToString("N") + ".tmp";
                temporaryFiles.Add(temporary);
                stagedFiles.Add(file.Path, temporary);
                File.WriteAllBytes(temporary, file.GetBytes(pair.Value));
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
            MappingSkipped = !HelperInvoked && plans.Count == 0;
            Log.LogMessage(MessageImportance.Low, !canMap
                ? "WXSG native C# line maps restored {0} generated files."
                : MappingSkipped
                    ? "WXSG native C# line maps are unchanged; reused {0} generated files (no helper)."
                    : "WXSG native C# line maps updated {0} generated files.",
                MappingSkipped ? files.Length : plans.Count);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException
                   or ArgumentException or InvalidOperationException or FormatException
                   or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            Log.LogError(null, "WXSG0311", null, null, 0, 0, 0, 0,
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
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                { Log.LogMessage(MessageImportance.Low, "Native C# mapping staging cleanup: {0}", error.Message); }
            }
        }
    }

    private XmlDocument CapturePages(NativePublication? publication)
    {
        var document = new XmlDocument { XmlResolver = null };
        document.AppendChild(document.CreateElement("Pages"));
        if (publication == null) return document;
        foreach (XmlElement original in publication.Document.SelectNodes("/NativeOutputs/Page")!
                     .Cast<XmlElement>().OrderBy(page => page.GetAttribute("OriginalPath"), StringComparer.OrdinalIgnoreCase))
        {
            var source = SourceFile.Read(original.GetAttribute("OriginalPath"));
            var prepared = SourceFile.Read(original.GetAttribute("Path"));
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

    private bool RunHelper(NativeCompilerLaunch launch, string input, string output)
    {
        var start = new ProcessStartInfo(launch.Executable, Quote(launch.CompilerAssembly) + " --map-csharp-lines " + Quote(input) + " " + Quote(output))
        {
            WorkingDirectory = ProjectDirectory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        using var running = new Process { StartInfo = start };
        var details = new StringBuilder();
        DataReceivedEventHandler capture = (_, args) =>
        {
            if (args.Data != null) lock (details) { if (details.Length < 8192) details.AppendLine(args.Data); }
        };
        running.OutputDataReceived += capture;
        running.ErrorDataReceived += capture;
        try
        {
            lock (gate)
            {
                if (cancelled) return false;
                HelperInvoked = true;
                process = running;
                running.Start();
            }
            running.BeginOutputReadLine();
            running.BeginErrorReadLine();
            if (!running.WaitForExit(30000))
            {
                try { running.Kill(); } catch (InvalidOperationException) { }
                running.WaitForExit();
                throw new IOException("Native generated C# mapping timed out.");
            }
            running.WaitForExit(); // Drain redirected callbacks.
            lock (gate) { if (cancelled) return false; }
            if (running.ExitCode != 0)
                throw new IOException("Native generated C# mapping failed: " + details.ToString());
            return true;
        }
        finally { lock (gate) process = null; }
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
        internal static SourceFile Read(string path)
        {
            var bytes = File.ReadAllBytes(path);
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
            var text = reader.ReadToEnd();
            var encoding = reader.CurrentEncoding;
            var signature = encoding.GetPreamble();
            var preamble = signature.Length != 0 && bytes.Take(signature.Length).SequenceEqual(signature) ? signature : Array.Empty<byte>();
            return new SourceFile(path, bytes, text, encoding, preamble);
        }
        internal byte[] GetBytes(string text) => preamble.Concat(encoding.GetBytes(text)).ToArray();
    }
}