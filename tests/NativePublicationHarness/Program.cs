using System.Security.Cryptography;
using System.Text;
using System.Xml;
using TypedXaml.Wpf.Build.Tasks;

namespace Wxsg.NativePublicationHarness;

// Source-linked protocol fault harness, not an installed MSBuild task or WPF test.
internal static class Program
{
    private static readonly UTF8Encoding Utf8 = new(false);

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--lease-cancellation")
                return CheckLeaseCancellation(args[1]);
            if (args.Length == 2 && args[0] == "--owner-recovery")
                return CheckOwnerRecovery(args[1]);
            if (args.Length == 2 && args[0] == "--candidate-tamper")
            {
                CheckObjectReuse(Path.Combine(args[1], "reuse"));
                CheckRetainedContext(Path.Combine(args[1], "retained-context"));
                CheckCandidateTamper(Path.Combine(args[1], "page"), "after-object", "view_harness.xaml",
                    "Text=\"new\"", "Text=\"bad\"");
                CheckCandidateTamper(Path.Combine(args[1], "context"), "after-context", NativePublicationStore.ManifestFileName,
                    "DefineConstants=\"B\"", "DefineConstants=\"C\"");
                Console.WriteLine("Source-linked Native publication: modified prepared page and context inputs rejected, previous records intact, retries passed.");
                return 0;
            }
            var (root, value, pause, readCurrent) = ParseArguments(args);
            var store = new NativePublicationStore(Path.Combine(root, "intermediate"), phase =>
            {
                if (phase != pause) return;
                File.WriteAllText(Path.Combine(root, phase + ".signal"),
                    $"{phase} {Environment.ProcessId}\n", Utf8);
                Thread.Sleep(Timeout.Infinite);
            });
            if (readCurrent)
            {
                var current = store.ReadCurrent()
                    ?? throw new InvalidDataException("No complete Native publication was found.");
                if (current.InputSignature != InputSignature(value))
                    throw new InvalidDataException("Current Native publication does not match the expected value.");
                Console.WriteLine($"Source-linked Native publication fault harness: read {value}.");
                return 0;
            }
            Publish(store, root, value);
            Console.WriteLine($"Source-linked Native publication fault harness: committed {value}.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Native publication fault harness: " + error.ToString());
            return 1;
        }
    }

    private static int CheckLeaseCancellation(string root)
    {
        if (!Path.IsPathFullyQualified(root) || Directory.Exists(root))
            throw new ArgumentException("Lease cancellation requires a fresh absolute root.");
        var owner = new NativePublicationStore(Path.Combine(root, "intermediate"));
        var contender = new NativePublicationStore(owner.IntermediateDirectory);
        var callbacks = 0;
        var cancelled = false;
        using (owner.AcquireMutation())
        {
            try
            {
                using var unexpected = contender.AcquireMutation(() =>
                {
                    if (++callbacks == 3) throw new OperationCanceledException();
                });
                throw new InvalidDataException("A contender acquired the active owner's lease.");
            }
            catch (OperationCanceledException) { cancelled = true; }
        }
        if (!cancelled || callbacks != 3)
            throw new InvalidDataException("Lease contention did not observe cancellation while retrying.");
        var occupied = Path.Combine(owner.WxsgRoot, "native.mutation.lock");
        if (File.Exists(occupied))
            throw new InvalidDataException("A completed lease should leave its path available to an older compiler.");
        File.WriteAllBytes(occupied, []);
        using (contender.AcquireMutation()) { }
        using (new FileStream(occupied, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        File.WriteAllText(occupied, "Unrelated reserved-path fixture.", Utf8);
        var existing = File.ReadAllBytes(occupied);
        var ticks = File.GetLastWriteTimeUtc(occupied).Ticks;
        var rejectedOccupied = false;
        try
        {
            using var unexpected = contender.AcquireMutation();
        }
        catch (InvalidDataException) { rejectedOccupied = true; }
        if (!rejectedOccupied || !existing.SequenceEqual(File.ReadAllBytes(occupied)) || ticks != File.GetLastWriteTimeUtc(occupied).Ticks)
            throw new InvalidDataException("Content at an occupied lease path changed.");
        Console.WriteLine("Source-linked Native mutation lease: cancellation, stale-file recovery and occupied-path preservation passed.");
        return 0;
    }

    private static int CheckOwnerRecovery(string root)
    {
        if (!Path.IsPathFullyQualified(root) || Directory.Exists(root))
            throw new ArgumentException("Owner recovery requires a fresh absolute root.");
        var original = Path.Combine(root, "Project");
        var relocated = Path.Combine(root, "Project Copy");
        Directory.CreateDirectory(original);
        Directory.CreateDirectory(relocated);
        var originalProject = Path.Combine(original, "NativePublicationHarness.csproj");
        File.WriteAllText(originalProject, "<Project />");
        var store = new NativePublicationStore(Path.Combine(original, "obj"));
        Publish(store, original, "NativePublicationHarness", "Original", "old");
        Publish(store, original, "NativePublicationHarness", "NewAssembly", "new");

        using (store.AcquireMutation())
        {
            var request = CreateRequest(original, store, "new");
            var current = store.ReadCurrentForOwner(request)
                ?? throw new InvalidDataException("The current owner could not reuse its complete publication.");
            if (current.InputSignature != InputSignature("new"))
                throw new InvalidDataException("The owned read did not return the latest complete publication.");

            if (!ReferenceEquals(store.ReadCurrentForOwner(request, current), current))
                throw new InvalidDataException("The verified owner inventory was parsed again.");

            var descriptor = File.ReadAllBytes(current.RecordPath);
            var modified = File.GetLastWriteTimeUtc(current.RecordPath);
            try
            {
                var corrupted = (byte[])descriptor.Clone();
                corrupted[0] ^= 1;
                File.WriteAllBytes(current.RecordPath, corrupted);
                File.SetLastWriteTimeUtc(current.RecordPath, modified);
                if (store.ReadCurrentForOwner(request, current)?.InputSignature != InputSignature("old"))
                    throw new InvalidDataException("The cached inventory masked a corrupt publication descriptor.");
            }
            finally
            {
                File.WriteAllBytes(current.RecordPath, descriptor);
                File.SetLastWriteTimeUtc(current.RecordPath, modified);
            }

            var page = ((XmlElement)current.Document.SelectSingleNode("/NativeOutputs/Page")!).GetAttribute("Path");
            var bytes = File.ReadAllBytes(page);
            var timestamp = File.GetLastWriteTimeUtc(page);
            try
            {
                var text = Utf8.GetString(bytes).Replace("Text=\"new\"", "Text=\"bad\"", StringComparison.Ordinal);
                File.WriteAllText(page, text, Utf8);
                File.SetLastWriteTimeUtc(page, timestamp);
                if (store.ReadCurrentForOwner(request, current)?.InputSignature != InputSignature("old"))
                    throw new InvalidDataException("The owned read did not fall back from the changed dependency.");

                var unrelated = CreateRequest(original, store, "old");
                unrelated.DocumentElement!.SetAttribute("ProjectName", "SecondProject");
                var rejected = false;
                try { store.ReadCurrentForOwner(unrelated, current); }
                catch (InvalidDataException) { rejected = true; }
                if (!rejected) throw new InvalidDataException("Another project was allowed to read owned storage after a dependency changed.");
            }
            finally
            {
                File.WriteAllBytes(page, bytes);
                File.SetLastWriteTimeUtc(page, timestamp);
            }
        }

        File.Move(originalProject, Path.Combine(original, "Renamed.csproj"));
        Publish(store, original, "Renamed", "NewAssembly", "old");
        var copiedStore = new NativePublicationStore(Path.Combine(relocated, "obj"));
        foreach (var record in store.RecordPaths())
        {
            Directory.CreateDirectory(copiedStore.Root);
            File.Copy(record, Path.Combine(copiedStore.Root, Path.GetFileName(record)));
        }

        var firstCopy = copiedStore.RecordPaths().First();
        var originalOwner = copiedStore.ReadDescriptor(firstCopy, allowRelocated: true)?.Document.DocumentElement
            ?? throw new InvalidDataException("The copied descriptor did not preserve its original owner.");
        if (NativePublicationStore.OwnsStorage(originalOwner, relocated, "UnrelatedProject", copiedStore.IntermediateDirectory))
            throw new InvalidDataException("An unrelated project in a matching relative layout was allowed to use copied storage.");

        var copiedRecord = copiedStore.RecordPaths().First();
        if (copiedStore.ReadDescriptor(copiedRecord, allowRelocated: true) is null || copiedStore.ReadCurrent() is not null)
            throw new InvalidDataException("Copied records should establish ownership without becoming reusable outputs.");
        var copiedRequest = CreateRequest(relocated, copiedStore, "new");
        copiedRequest.DocumentElement!.SetAttribute("ProjectName", "Renamed");
        using (copiedStore.AcquireMutation())
            if (copiedStore.ReadCurrentForOwner(copiedRequest) is not null)
                throw new InvalidDataException("An owned read must not reuse dependency paths from relocated storage.");

        Publish(copiedStore, relocated, "Renamed", "NewAssembly", "new");
        if (store.ReadCurrent()?.InputSignature != InputSignature("old") ||
            copiedStore.ReadCurrent()?.InputSignature != InputSignature("new"))
            throw new InvalidDataException("The two project copies did not publish independently.");

        Console.WriteLine("Source-linked Native publication owner: assembly rename, project rename, relocation and conflicting owner passed.");
        return 0;

        static void Publish(NativePublicationStore target, string project, string projectName, string assemblyName, string value)
        {
            var request = CreateRequest(project, target, value);
            request.DocumentElement!.SetAttribute("ProjectName", projectName);
            request.DocumentElement.SetAttribute("AssemblyName", assemblyName);
            var staging = target.NewStagingDirectory();
            try
            {
                var candidateRoot = Path.Combine(staging, "candidate");
                var candidate = CreateCandidate(project, candidateRoot, value);
                using var mutation = target.AcquireMutation();
                target.ValidateOwner(request);
                target.Commit(target.Prepare(request, InputSignature(value), candidate, candidateRoot, staging));
            }
            finally { target.RemoveStagingDirectory(staging); }
        }
    }

    private static void CheckObjectReuse(string root)
    {
        if (!Path.IsPathFullyQualified(root) || Directory.Exists(root))
            throw new ArgumentException("Object reuse verification requires a fresh absolute root.");
        var store = new NativePublicationStore(Path.Combine(root, "intermediate"));
        var previous = Publish(store, root, "old", InputSignature("old"));
        var page = ((XmlElement)previous.Document.SelectSingleNode("/NativeOutputs/Page")!).GetAttribute("Path");
        var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(page)));
        var staging = store.NewStagingDirectory();
        try
        {
            // A C# change regenerated the binding source but left the page identical.
            // The new candidate should not need to stage another copy of the page.
            var request = CreateRequest(root, store, "new");
            var candidateRoot = Path.Combine(staging, "candidate");
            var candidate = CreateCandidate(root, candidateRoot, "new");
            // A worker-supplied marker alone must not authorize reuse of the old
            // context. Only a signature calculated by the build task can do that.
            candidate.DocumentElement!.SetAttribute("SharedInputs", InputSignature("old"));
            candidate.DocumentElement.SetAttribute("WorkerInputs", InputSignature("old"));
            var marker = (XmlElement)candidate.SelectSingleNode("/NativeOutputs/File[1]")!;
            File.Delete(marker.GetAttribute("Path"));
            using var mutation = store.AcquireMutation();
            previous = store.ReadCurrentForOwner(request) ?? throw new InvalidDataException("Missing baseline.");
            NativePublication Prepare() => store.Prepare(request, InputSignature("new"), candidate, candidateRoot, staging, previous);

            marker.SetAttribute("PreviousSHA256", new string('0', 64));
            try
            {
                Prepare();
                throw new InvalidOperationException("Accepted an object with the wrong digest.");
            }
            catch (InvalidDataException error) when (error.Message.StartsWith("No matching Native object", StringComparison.Ordinal)) { }

            marker.SetAttribute("PreviousSHA256", digest);
            // Exercise UTF-8 and XML escaping across multiple output buffers.
            var map = string.Concat(Enumerable.Repeat("Ångström & <東京> \"📄\"\r\n", 2048));
            ((XmlElement)candidate.SelectSingleNode("/NativeOutputs/Page")!).SetAttribute("SourceMap", map);
            var updated = Prepare();
            store.Commit(updated);
            var xml = updated.Document.OuterXml;
            var checksum = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(xml)));
            if (!File.ReadAllBytes(updated.RecordPath).SequenceEqual(Utf8.GetBytes(xml + "\n<!-- WXSG-COMMIT:" + checksum + " -->\n")))
                throw new InvalidDataException("Native publication bytes differ from the schema 2 record format.");
            var current = store.ReadCurrent() ?? throw new InvalidDataException("Missing updated publication.");
            var binding = ((XmlElement)current.Document.SelectSingleNode("/NativeOutputs/Source")!).GetAttribute("Path");
            if (current.InputSignature != InputSignature("new") ||
                !File.ReadAllText(current.InputsPath).Contains("DefineConstants=\"B\"", StringComparison.Ordinal) ||
                ((XmlElement)current.Document.SelectSingleNode("/NativeOutputs/Page")!).GetAttribute("Path") != page ||
                !File.ReadAllText(binding).Contains("Value = \"new\"", StringComparison.Ordinal) ||
                current.Document.SelectSingleNode("//*[@PreviousSHA256]") is not null)
                throw new InvalidDataException("Reused page or regenerated binding missing from updated publication.");

            // The content digest still matches. A retained page nevertheless has
            // to keep the exact stamp verified at the start of the request.
            previous = current;
            var stamp = File.GetLastWriteTimeUtc(page);
            try
            {
                File.SetLastWriteTimeUtc(page, stamp.AddMinutes(1));
                Prepare();
                throw new InvalidOperationException("A touched page was silently adopted during publication.");
            }
            catch (InvalidDataException error) when (error.Message == "Native publication dependencies changed during preparation.") { }
            finally { File.SetLastWriteTimeUtc(page, stamp); }
            if (store.ReadCurrent()?.RecordPath != current.RecordPath)
                throw new InvalidDataException("Restoring the page stamp did not recover the last good publication.");
        }
        finally { store.RemoveStagingDirectory(staging); }
    }

    private static void CheckRetainedContext(string root)
    {
        if (!Path.IsPathFullyQualified(root) || Directory.Exists(root))
            throw new ArgumentException("Context verification requires a fresh absolute root.");
        var store = new NativePublicationStore(Path.Combine(root, "intermediate"));
        var workerInputs = InputSignature("worker");
        Publish(store, root, "old", workerInputs);
        var request = CreateRequest(root, store, "old");
        using var mutation = store.AcquireMutation();
        var previous = store.ReadCurrentForOwner(request) ?? throw new InvalidDataException("Missing baseline.");
        var staging = store.NewStagingDirectory();
        var path = previous.InputsPath;
        var text = File.ReadAllText(path, Utf8);
        var time = File.GetLastWriteTimeUtc(path);
        try
        {
            // Corrupt the context between input validation and a source edit.
            // Reusing it must retain the original expected hash.
            File.WriteAllText(path, text.Replace("DefineConstants=\"A\"", "DefineConstants=\"B\""), Utf8);
            File.SetLastWriteTimeUtc(path, time);
            var candidateRoot = Path.Combine(staging, "candidate");
            var candidate = CreateCandidate(root, candidateRoot, "new");
            candidate.DocumentElement!.SetAttribute("WorkerInputs", workerInputs);
            candidate.DocumentElement.SetAttribute("SharedInputs", InputSignature("new"));
            store.Prepare(request, InputSignature("new"), candidate, candidateRoot, staging, previous, workerInputs);
            throw new InvalidOperationException("A modified retained context escaped final validation.");
        }
        catch (InvalidDataException error) when (error.Message == "Native publication dependencies changed during preparation.") { }
        finally
        {
            File.WriteAllText(path, text, Utf8);
            File.SetLastWriteTimeUtc(path, time);
            store.RemoveStagingDirectory(staging);
        }
        if (store.ReadCurrent()?.RecordPath != previous.RecordPath)
            throw new InvalidDataException("Restoring the original context did not recover the previous publication.");
    }

    private static void CheckCandidateTamper(string root, string checkpoint, string fileName, string expected, string replacement)
    {
        if (!Path.IsPathFullyQualified(root) || Directory.Exists(root))
            throw new ArgumentException("Candidate tamper verification requires a fresh absolute root.");
        var store = new NativePublicationStore(Path.Combine(root, "intermediate"));
        var previous = Publish(store, root, "old");
        var previousDependency = DependencyPath(previous);
        var previousRecord = File.ReadAllBytes(previous.RecordPath);
        var tampered = false;
        var changed = new NativePublicationStore(store.IntermediateDirectory, phase =>
        {
            if (phase != checkpoint) return;
            var path = Directory.EnumerateFiles(store.ContentRoot, fileName, SearchOption.AllDirectories)
                .Single(file => file != previousDependency);
            var before = new FileInfo(path);
            var length = before.Length;
            var time = before.LastWriteTimeUtc;
            var text = File.ReadAllText(path, Utf8);
            if (!text.Contains(expected, StringComparison.Ordinal))
                throw new InvalidOperationException($"The checkpoint did not receive the intended {fileName}.");
            File.WriteAllText(path, text.Replace(expected, replacement, StringComparison.Ordinal), Utf8);
            File.SetLastWriteTimeUtc(path, time);
            var after = new FileInfo(path);
            if (after.Length != length || after.LastWriteTimeUtc != time)
                throw new InvalidDataException("The tamper case must preserve file length and timestamp.");
            tampered = true;
        });
        var rejected = false;
        try { Publish(changed, root, "new"); }
        catch (InvalidDataException error) when (error.Message == "Native publication dependencies changed during preparation.")
        {
            rejected = true;
        }
        if (!tampered || !rejected || store.RecordPaths().Single() != previous.RecordPath ||
            store.ReadCurrent()?.RecordPath != previous.RecordPath || !previousRecord.SequenceEqual(File.ReadAllBytes(previous.RecordPath)))
            throw new InvalidDataException($"Modified {fileName} was not rejected with the previous publication intact.");

        var retry = Publish(store, root, "new");
        if (store.ReadCurrent()?.RecordPath != retry.RecordPath ||
            !File.ReadAllText(DependencyPath(retry), Utf8).Contains(expected, StringComparison.Ordinal))
            throw new InvalidDataException($"The retry did not publish the intended {fileName}.");

        string DependencyPath(NativePublication publication) => fileName == NativePublicationStore.ManifestFileName
            ? publication.InputsPath
            : ((XmlElement)publication.Document.SelectSingleNode("/NativeOutputs/Page")!).GetAttribute("Path");
    }

    private static NativePublication Publish(NativePublicationStore store, string root, string value, string? workerInputs = null)
    {
        var staging = store.NewStagingDirectory();
        try
        {
            var request = CreateRequest(root, store, value);
            var candidateRoot = Path.Combine(staging, "candidate");
            var candidate = CreateCandidate(root, candidateRoot, value);
            if (workerInputs != null)
            {
                candidate.DocumentElement!.SetAttribute("WorkerInputs", workerInputs);
                candidate.DocumentElement.SetAttribute("SharedInputs", InputSignature(value));
            }
            using var mutation = store.AcquireMutation();
            var publication = store.Prepare(request, InputSignature(value), candidate, candidateRoot, staging);
            store.Commit(publication);
            return publication;
        }
        finally { store.RemoveStagingDirectory(staging); }
    }

    private static (string Root, string Value, string? Pause, bool ReadCurrent) ParseArguments(string[] args)
    {
        const string usage = "Use --root <absoluteDirectory> --value <old|new> [--pause <after-object|before-commit|after-commit> | --read-current].";
        string? root = null;
        string? value = null;
        string? pause = null;
        var readCurrent = false;
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--read-current" && !readCurrent)
            {
                readCurrent = true;
                continue;
            }
            if (++index == args.Length) throw new ArgumentException(usage);
            switch (option)
            {
                case "--root" when root is null:
                    root = args[index];
                    break;
                case "--value" when value is null:
                    value = args[index];
                    break;
                case "--pause" when pause is null:
                    pause = args[index];
                    break;
                default:
                    throw new ArgumentException(usage);
            }
        }
        if (root is null || !Path.IsPathFullyQualified(root) || value is not ("old" or "new") ||
            pause is not (null or "after-object" or "before-commit" or "after-commit") || (readCurrent && pause is not null))
            throw new ArgumentException(usage);
        return (Path.GetFullPath(root), value, pause, readCurrent);
    }

    private static XmlDocument CreateRequest(string root, NativePublicationStore store, string value)
    {
        var request = NewDocument("NativeCompilation");
        var compilation = request.DocumentElement!;
        compilation.SetAttribute("SchemaVersion", "2");
        compilation.SetAttribute("ProjectName", "NativePublicationHarness");
        compilation.SetAttribute("AssemblyName", "NativePublicationHarness");
        compilation.SetAttribute("ProjectDirectory", root);
        compilation.SetAttribute("IntermediateDirectory", store.IntermediateDirectory);
        compilation.SetAttribute("ContextSourcePath", Path.Combine(store.WxsgRoot, NativePublicationStore.SourceFileName));
        compilation.SetAttribute("DefineConstants", CanonicalInput(value));
        var pages = request.CreateElement("Pages");
        compilation.AppendChild(pages);
        var page = request.CreateElement("Item");
        page.SetAttribute("Path", Path.Combine(root, "View.xaml"));
        SetPageMetadata(page);
        pages.AppendChild(page);
        compilation.AppendChild(request.CreateElement("AdditionalFiles"));
        return request;
    }

    private static XmlDocument CreateCandidate(string root, string candidateRoot, string value)
    {
        var preparedPath = Path.Combine(candidateRoot, "prepared", "view_harness.xaml");
        var bindingPath = Path.Combine(candidateRoot, "bindings", "Harness.native-bindings.g.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(preparedPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(bindingPath)!);
        File.WriteAllText(preparedPath,
            $"<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><TextBlock Text=\"{value}\" /></UserControl>", Utf8);
        File.WriteAllText(bindingPath,
            $"namespace NativePublicationHarness; internal static class BindingValue {{ internal const string Value = \"{value}\"; }}\n", Utf8);

        var candidate = NewDocument("NativeOutputs");
        var output = candidate.DocumentElement!;
        var page = candidate.CreateElement("Page");
        page.SetAttribute("OriginalPath", Path.Combine(root, "View.xaml"));
        page.SetAttribute("Path", preparedPath);
        SetPageMetadata(page);
        output.AppendChild(page);
        var source = candidate.CreateElement("Source");
        source.SetAttribute("Path", bindingPath);
        output.AppendChild(source);
        var manifestPath = Path.Combine(candidateRoot, "outputs.xml");
        foreach (var path in new[] { preparedPath, bindingPath, manifestPath })
        {
            var file = candidate.CreateElement("File");
            file.SetAttribute("Path", path);
            output.AppendChild(file);
        }
        File.WriteAllText(manifestPath, candidate.OuterXml, Utf8);
        return candidate;
    }

    private static XmlDocument NewDocument(string rootName)
    {
        var document = new XmlDocument { XmlResolver = null };
        document.AppendChild(document.CreateElement(rootName));
        return document;
    }

    private static void SetPageMetadata(XmlElement page)
    {
        page.SetAttribute("TargetPath", "View.xaml");
        page.SetAttribute("PhysicalTargetPath", "View.xaml");
        page.SetAttribute("SourceItemGroup", "Page");
        page.SetAttribute("NamespaceOnly", "false");
    }

    // Canonical A/B input tokens make the expected signatures independent of Roslyn.
    private static string CanonicalInput(string value) => value == "old" ? "A" : "B";

    private static string InputSignature(string value) =>
        Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(CanonicalInput(value))));
}
