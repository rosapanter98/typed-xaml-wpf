using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class NativePreparationTaskTests
{
    private const int WorkerTimeoutSeconds = 8;

    [Theory]
    [InlineData("omit")]
    [InlineData("missing")]
    [InlineData("timeout")]
    public async Task FailedPreparationPreservesBothPreparedPagesUntilACompleteRetry(string workerFault)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml native preparation ");
        try
        {
            var root = directory.FullName;
            var intermediate = Path.Combine(root, "obj");
            var store = Path.Combine(intermediate, "wxsg");
            var records = Path.Combine(store, "native");
            var staging = Path.Combine(store, "native-staging");
            var fault = Path.Combine(root, "candidate fault");
            var first = Path.Combine(root, "Loan colors.xaml");
            var second = Path.Combine(root, "Return colors.xaml");
            File.WriteAllText(first, Dictionary("Loan", "Gold"));
            File.WriteAllText(second, Dictionary("Return", "Coral"));
            var project = WriteProject(root, intermediate,
                Selected(first, "Themes/Loan.xaml"), Selected(second, "Themes/Return.xaml"));

            var baseline = await BuildTaskTestHost.Run(project, "Prepare");
            Assert.True(baseline.ExitCode == 0, baseline.Text);
            Assert.Contains($"Reused=False, originals=[{first};{second}]", baseline.Text, StringComparison.OrdinalIgnoreCase);
            var baselineRecord = Assert.Single(Directory.GetFiles(records, "publication_*.xml"));
            var originalPages = ReadPages(baselineRecord);
            Assert.Equal(Dictionary("Loan", "Gold"), File.ReadAllText(originalPages[0]));
            Assert.Equal(Dictionary("Return", "Coral"), File.ReadAllText(originalPages[1]));
            var lastGood = Snapshot(store);

            File.WriteAllText(first, Dictionary("Loan", "OrangeRed"));
            File.WriteAllText(fault, workerFault);
            var failed = await BuildTaskTestHost.Run(project, "Prepare");
            Assert.NotEqual(0, failed.ExitCode);
            if (workerFault == "timeout")
            {
                Assert.Contains($"error TX0306: The Native compiler did not finish within {WorkerTimeoutSeconds} seconds.",
                    failed.Text, StringComparison.Ordinal);
                // The worker publishes this receipt after writing both private outputs.
                var discarded = ReadPages(Path.Combine(root, "completed candidate.xml"));
                Assert.All(discarded, path => Assert.False(File.Exists(path)));
            }
            else if (workerFault == "missing")
            {
                Assert.Contains("error TX0306:", failed.Text, StringComparison.Ordinal);
                Assert.Contains(Path.GetFileName(second), failed.Text, StringComparison.Ordinal);
            }
            else
                Assert.Contains("error TX0306: Native output omitted a selected Page.", failed.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("MSB4018", failed.Text);
            Assert.Equal(lastGood, Snapshot(store));
            Assert.Empty(Directory.EnumerateFileSystemEntries(staging));

            File.Delete(fault);
            var retry = await BuildTaskTestHost.Run(project, "Prepare");
            Assert.True(retry.ExitCode == 0, retry.Text);
            Assert.Contains($"Reused=False, originals=[{first};{second}]", retry.Text, StringComparison.OrdinalIgnoreCase);
            var publications = Directory.GetFiles(records, "publication_*.xml").Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(2, publications.Length);
            Assert.Equal(baselineRecord, publications[0]);
            var nextPages = ReadPages(publications[1]);
            Assert.Equal(Dictionary("Loan", "OrangeRed"), File.ReadAllText(nextPages[0]));
            Assert.Equal(originalPages[1], nextPages[1]);
            Assert.Equal(Dictionary("Return", "Coral"), File.ReadAllText(nextPages[1]));
            var latest = Snapshot(store);

            var reuse = await BuildTaskTestHost.Run(project, "Prepare");
            Assert.True(reuse.ExitCode == 0, reuse.Text);
            Assert.Contains($"Reused=True, originals=[{first};{second}]", reuse.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(latest, Snapshot(store));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WorkerSharedInputsIgnoreSelectedPageEditsButTrackReferenceContentsAndAliases()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml shared inputs ");
        try
        {
            var root = directory.FullName;
            var intermediate = Path.Combine(root, "obj");
            var records = Path.Combine(intermediate, "wxsg", "native");
            var first = Path.Combine(root, "Loan.xaml");
            var second = Path.Combine(root, "Return.xaml");
            File.WriteAllText(first, Dictionary("Loan", "Gold"));
            File.WriteAllText(second, Dictionary("Return", "Coral"));
            var reference = Path.Combine(directory.CreateSubdirectory("refs").FullName, "Model.dll");
            File.WriteAllBytes(reference, [1, 2, 3]);
            var project = WriteProject(root, intermediate,
                Selected(first, "Loan.xaml"), Selected(second, "Return.xaml"),
                new XElement("Reference", new XAttribute("Include", reference)));

            var baseline = await Prepare();
            File.WriteAllText(first, Dictionary("Loan", "Blue"));
            Assert.Equal(baseline, await Prepare());

            var timestamp = File.GetLastWriteTimeUtc(reference);
            File.WriteAllBytes(reference, [1, 2, 4]);
            File.SetLastWriteTimeUtc(reference, timestamp);
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(reference));
            var changedReference = await Prepare();
            Assert.NotEqual(baseline, changedReference);

            var definition = XDocument.Load(project);
            definition.Descendants("Reference").Single().SetElementValue("Aliases", "ModelAlias");
            definition.Save(project);
            Assert.NotEqual(changedReference, await Prepare());

            async Task<string> Prepare()
            {
                var build = await BuildTaskTestHost.Run(project, "Prepare");
                Assert.True(build.ExitCode == 0, build.Text);
                var record = Directory.GetFiles(records, "publication_*.xml").Order(StringComparer.Ordinal).Last();
                var publication = XDocument.Load(record).Root!;
                var digest = (string)publication.Attribute("SharedInputs")!;
                Assert.Equal(64, digest.Length);
                Assert.Contains("RequestSharedInputs=" + digest, build.Text, StringComparison.Ordinal);
                var retained = XDocument.Load((string)publication.Attribute("ContextManifestPath")!).Root!;
                Assert.Null(retained.Attribute(XName.Get("SharedInputs", "urn:typed-xaml:native-input-snapshot")));
                return digest;
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task LargePublicationDetectsSameSizeSameTimeEditsAndRepairsCorruptOutput()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml batch ");
        try
        {
            var root = directory.FullName;
            var intermediate = Path.Combine(root, "obj");
            var records = Path.Combine(intermediate, "wxsg", "native");
            var paths = Enumerable.Range(1, 160).Select(i => Path.Combine(root, $"Theme{i:D3}.xaml")).ToArray();
            foreach (var path in paths) File.WriteAllText(path, Dictionary("Accent", "Gold"));
            var project = WriteProject(root, intermediate, paths.Select(path => Selected(path, Path.GetFileName(path))).ToArray());

            var first = await Prepare(reused: false);
            Assert.Equal(first, await Prepare(reused: true));

            // Force a second revision of the same logical page into the same bucket.
            // Keep the input length unchanged even with different checkout line endings.
            var bucket = SHA256.HashData(File.ReadAllBytes(paths[^1]))[0] >> 4;
            var color = Enumerable.Range(0, 4096).Select(i => $"#{i:X3}").First(value =>
                SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Dictionary("Accent", value)))[0] >> 4 == bucket);
            ReplaceWithoutTouchingTime(paths[^1], color);
            var edited = await Prepare(reused: false);
            Assert.Equal(first[0], edited[0]);
            Assert.Equal(Dictionary("Accent", "Gold"), File.ReadAllText(first[^1]));
            Assert.Equal(Dictionary("Accent", color), File.ReadAllText(edited[^1]));

            ReplaceWithoutTouchingTime(edited[^1], "Pink");
            var repaired = await Prepare(reused: false);
            Assert.Equal(Dictionary("Accent", "Gold"), File.ReadAllText(first[^1]));
            Assert.Equal(Dictionary("Accent", "Pink"), File.ReadAllText(edited[^1]));
            Assert.Equal(Dictionary("Accent", color), File.ReadAllText(repaired[^1]));
            Assert.Equal(repaired, await Prepare(reused: true));

            async Task<string[]> Prepare(bool reused)
            {
                var build = await BuildTaskTestHost.Run(project, "Prepare");
                Assert.True(build.ExitCode == 0, build.Text);
                Assert.Contains($"Reused={reused}, originals=[{string.Join(";", paths)}]", build.Text, StringComparison.OrdinalIgnoreCase);
                var record = Directory.GetFiles(records, "publication_*.xml").Order(StringComparer.Ordinal).Last();
                return XDocument.Load(record).Root!.Elements("Page").Select(e => (string)e.Attribute("Path")!).ToArray();
            }

            static void ReplaceWithoutTouchingTime(string path, string color)
            {
                var time = File.GetLastWriteTimeUtc(path);
                var length = new FileInfo(path).Length;
                File.WriteAllText(path, Dictionary("Accent", color));
                File.SetLastWriteTimeUtc(path, time);
                Assert.Equal(length, new FileInfo(path).Length);
                Assert.Equal(time, File.GetLastWriteTimeUtc(path));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string WriteProject(string root, string intermediate, params XElement[] pages)
    {
        var worker = CreateCandidateWorker(root);
        var taskAssembly = Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
        var project = Path.Combine(root, "Prepare.proj");
        new XElement("Project",
            new XElement("UsingTask", new XAttribute("TaskName", "WxsgPrepareNativeXaml"), new XAttribute("AssemblyFile", taskAssembly)),
            new XElement("ItemGroup", pages),
            new XElement("Target", new XAttribute("Name", "Prepare"),
                new XElement("WxsgPrepareNativeXaml", new XAttribute("Pages", "@(SelectedPage)"),
                    new XAttribute("References", "@(Reference)"),
                    new XAttribute("CompilerAssembly", worker), new XAttribute("ProjectDirectory", root),
                    new XAttribute("IntermediateDirectory", intermediate), new XAttribute("AssemblyName", "Prepare"),
                    new XAttribute("ProjectName", "Prepare"), new XAttribute("TimeoutSeconds", WorkerTimeoutSeconds),
                    new XElement("Output", new XAttribute("TaskParameter", "PreparationSkipped"), new XAttribute("PropertyName", "Reused")),
                    new XElement("Output", new XAttribute("TaskParameter", "PreparedPages"), new XAttribute("ItemName", "Prepared"))),
                new XElement("Message", new XAttribute("Importance", "high"),
                    new XAttribute("Text", "Reused=$(Reused), originals=[@(Prepared->'%(WxsgOriginalPath)')]")))).Save(project);
        return project;
    }

    private static XElement Selected(string path, string targetPath) =>
        new("SelectedPage", new XAttribute("Include", path), new XElement("TargetPath", targetPath),
            new XElement("WxsgOriginalTargetPath", targetPath), new XElement("WxsgPhysicalTargetPath", targetPath),
            new XElement("SourceItemGroup", "Page"), new XElement("WxsgNamespaceOnly", "true"));

    private static string Dictionary(string key, string color) =>
        $"""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <SolidColorBrush x:Key="{key}" Color="{color}" />
        </ResourceDictionary>
        """;

    private static string[] ReadPages(string publication)
    {
        var pages = XDocument.Load(publication).Root!.Elements("Page").Select(e => (string)e.Attribute("Path")!).ToArray();
        Assert.Equal(2, pages.Length);
        return pages;
    }

    [Fact]
    public async Task AdditionalFilePathMetadataDoesNotReplaceItsPhysicalPathAndAbandonedStagingIsRemoved()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml additional files ");
        try
        {
            var root = directory.FullName;
            var intermediate = Path.Combine(root, "obj");
            var first = Path.Combine(root, "Loan.xaml");
            var second = Path.Combine(root, "Return.xaml");
            File.WriteAllText(first, Dictionary("Loan", "Gold"));
            File.WriteAllText(second, Dictionary("Return", "Coral"));
            var text = Path.Combine(root, "words.txt");
            File.WriteAllText(text, "words");
            var project = WriteProject(root, intermediate, Selected(first, "Loan.xaml"), Selected(second, "Return.xaml"),
                new XElement("Words", new XAttribute("Include", text), new XElement("Path", "logical/words.txt")));
            var definition = XDocument.Load(project);
            definition.Descendants("WxsgPrepareNativeXaml").Single().SetAttributeValue("AdditionalFiles", "@(Words)");
            definition.Root!.Add(
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgAcquireIntermediateLease"),
                    new XAttribute("AssemblyFile", Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll"))),
                new XElement("Target", new XAttribute("Name", "Lease"),
                    new XElement("WxsgAcquireIntermediateLease", new XAttribute("ProjectFile", Path.Combine(root, "Prepare.csproj")),
                        new XAttribute("IntermediateDirectory", intermediate))));
            definition.Save(project);

            var build = await BuildTaskTestHost.Run(project, "Prepare");
            Assert.True(build.ExitCode == 0, build.Text);
            var record = Assert.Single(Directory.GetFiles(Path.Combine(intermediate, "wxsg", "native"), "publication_*.xml"));
            var context = XDocument.Load((string)XDocument.Load(record).Root!.Attribute("ContextManifestPath")!).Root!;
            var item = Assert.Single(context.Element("AdditionalFiles")!.Elements("Item"));
            Assert.Equal(text, (string?)item.Attribute("Path"));
            var metadata = Assert.Single(item.Elements("Metadata"));
            Assert.Equal(("Path", "logical/words.txt"), ((string?)metadata.Attribute("Name"), (string?)metadata.Attribute("Value")));

            var staging = Path.Combine(intermediate, "wxsg", "native-staging");
            var abandoned = Directory.CreateDirectory(Path.Combine(staging, Guid.NewGuid().ToString("N"), "candidate")).Parent!;
            var unrelated = Directory.CreateDirectory(Path.Combine(staging, "keep"));
            var lease = await BuildTaskTestHost.Run(project, "Lease");
            Assert.True(lease.ExitCode == 0, lease.Text);
            Assert.False(Directory.Exists(abandoned.FullName));
            Assert.True(Directory.Exists(unrelated.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static (string Path, string Hash, long Timestamp)[] Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => (path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), File.GetLastWriteTimeUtc(path).Ticks))
            .ToArray();

    private static string CreateCandidateWorker(string root)
    {
        // Only the output protocol is faked. MSBuild sends its normal private request and owns the publication.
        const string source = """
            using System.IO;
            using System.Linq;
            using System.Threading;
            using System.Xml.Linq;

            var request = XDocument.Load(args[0]).Root!;
            System.Console.WriteLine("RequestSharedInputs=" + request.Attribute(XName.Get("SharedInputs", "urn:typed-xaml:native-input-snapshot"))?.Value);
            var project = (string)request.Attribute("ProjectDirectory")!;
            var faultPath = Path.Combine(project, "candidate fault");
            var fault = File.Exists(faultPath) ? File.ReadAllText(faultPath) : "";
            var originals = request.Element("Pages")!.Elements("Item").ToArray();
            if (originals.Length < 2) return 5;
            var candidate = args[2];
            Directory.CreateDirectory(candidate);
            var result = new XElement("NativeOutputs");
            foreach (var original in originals.Take(fault == "omit" ? 1 : originals.Length))
            {
                var input = (string)original.Attribute("Path")!;
                var path = Path.Combine(candidate, Path.GetFileName(input));
                // Declare both outputs, but leave the second file missing. The first
                // page must stay in staging even though its new contents are valid.
                if (fault != "missing" || original != originals[1]) File.Copy(input, path);
                result.Add(new XElement("Page", new XAttribute("Path", path), new XAttribute("OriginalPath", input),
                    original.Attribute("TargetPath")!, original.Attribute("PhysicalTargetPath")!,
                    original.Attribute("SourceItemGroup")!, original.Attribute("NamespaceOnly")!));
                result.Add(new XElement("File", new XAttribute("Path", path)));
            }
            var manifest = Path.Combine(candidate, "outputs.xml");
            result.Add(new XElement("File", new XAttribute("Path", manifest)));
            result.Save(manifest);
            if (fault == "timeout")
            {
                File.Copy(manifest, Path.Combine(project, "completed candidate.xml"));
                Thread.Sleep(Timeout.Infinite);
            }
            return 0;
            """;

        var worker = Path.Combine(root, "Candidate worker.dll");
        var runtime = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = runtime.Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Candidate worker", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var emit = compilation.Emit(worker);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        File.Copy(Path.ChangeExtension(typeof(NativePreparationTaskTests).Assembly.Location, ".runtimeconfig.json"),
            Path.ChangeExtension(worker, ".runtimeconfig.json"));
        return worker;
    }
}
