using System.Security.Cryptography;
using System.Text;
using System.Xml;
using XamlToCSharpGenerator.Build.Tasks;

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
            var staging = store.NewStagingDirectory();
            try
            {
                var request = CreateRequest(root, store, value);
                var candidateRoot = Path.Combine(staging, "candidate");
                var candidate = CreateCandidate(root, candidateRoot, value);
                using var mutation = store.AcquireMutation();
                var publication = store.Prepare(request, InputSignature(value), candidate, candidateRoot, staging);
                store.Commit(publication);
                Console.WriteLine($"Source-linked Native publication fault harness: committed {value}.");
                return 0;
            }
            finally
            {
                store.RemoveStagingDirectory(staging);
            }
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
        using (contender.AcquireMutation()) { }
        if (Directory.EnumerateFiles(owner.WxsgRoot).Any())
            throw new InvalidDataException("A released/cancelled mutation lease left an artifact.");
        var occupied = Path.Combine(owner.WxsgRoot, "native.mutation.lock");
        File.WriteAllText(occupied, "Unrelated reserved-path fixture.", Utf8);
        var existing = File.ReadAllBytes(occupied);
        var ticks = File.GetLastWriteTimeUtc(occupied).Ticks;
        callbacks = 0;
        cancelled = false;
        try
        {
            using var unexpected = contender.AcquireMutation(() =>
            {
                if (++callbacks == 3) throw new OperationCanceledException();
            });
            throw new InvalidDataException("An occupied lease path was opened as an owned lease.");
        }
        catch (OperationCanceledException) { cancelled = true; }
        if (!cancelled || !existing.SequenceEqual(File.ReadAllBytes(occupied)) || ticks != File.GetLastWriteTimeUtc(occupied).Ticks)
            throw new InvalidDataException("Content at an occupied lease path changed.");
        Console.WriteLine("Source-linked Native mutation lease: cancellation, reacquisition and occupied-path preservation passed.");
        return 0;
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
