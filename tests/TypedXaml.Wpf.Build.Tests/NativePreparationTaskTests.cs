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

    [Fact]
    public async Task Build_profile_explains_edits_without_changing_the_cache_or_logging_paths_and_values()
    {
        var directory = Directory.CreateTempSubdirectory("private build profile ");
        try
        {
            var root = directory.FullName;
            var intermediate = Path.Combine(root, "obj");
            var records = Path.Combine(intermediate, "wxsg", "native");
            var pages = Enumerable.Range(0, 5).Select(i => Path.Combine(root, $"View{i}.xaml")).ToArray();
            foreach (var page in pages) File.WriteAllText(page, Dictionary("SensitiveKey", "Gold"));
            var dependency = Path.Combine(directory.CreateSubdirectory("private").FullName, "PrivateModel.dll");
            File.WriteAllBytes(dependency, [1, 2, 3]);
            var project = WriteProject(root, intermediate,
                [.. pages.Select(path => Selected(path, "PrivateFolder/" + Path.GetFileName(path))),
                 new XElement("Reference", new XAttribute("Include", dependency))]);

            var cold = await Run();
            Assert.Contains("cache miss (no valid publication)", cold);
            Assert.Contains("5 pages, 0 reused, 5 regenerated", cold);
            Assert.Contains("standalone (reuse disabled)", cold);
            var record = Assert.Single(Directory.GetFiles(records, "publication_*.xml"));
            var original = File.ReadAllBytes(record);
            var off = await BuildTaskTestHost.Run(project, "Prepare");
            Assert.True(off.ExitCode == 0, off.Text);
            Assert.DoesNotContain("Typed XAML build |", off.Text);
            Assert.Contains("Reused=True", off.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("cache hit | 5 pages, 5 reused, 0 regenerated | compiler skipped", await Run());
            Assert.Equal(record, Assert.Single(Directory.GetFiles(records, "publication_*.xml")));
            Assert.Equal(original, File.ReadAllBytes(record));

            File.WriteAllText(pages[3], Dictionary("SensitiveKey", "Coral"));
            var edit = await Run();
            Assert.Contains("XAML changed View3.xaml", edit);
            Assert.DoesNotContain("View0.xaml", edit);
            Assert.Contains("4 rechecked", edit);
            foreach (var page in pages) File.WriteAllText(page, Dictionary("SensitiveKey", "Azure"));
            Assert.Contains("View0.xaml, View1.xaml, View2.xaml +2 more", await Run());
            File.WriteAllBytes(dependency, [1, 2, 4]);
            Assert.Contains("cache miss (references changed)", await Run());

            async Task<string> Run()
            {
                var build = await BuildTaskTestHost.Run(project, "Prepare", "-p:TypedXamlBuildProfile=true");
                Assert.True(build.ExitCode == 0, build.Text);
                var line = Assert.Single(build.Text.Split('\n'), s => s.Contains("Typed XAML build |", StringComparison.Ordinal));
                Assert.Matches(@"\d+ ms \(inputs \d+, cache \d+, compiler \d+, other \d+\)", line);
                foreach (var value in new[] { root, "PrivateFolder", "PrivateModel", "SensitiveKey", "Coral", "Azure" })
                    Assert.DoesNotContain(value, line, StringComparison.OrdinalIgnoreCase);
                return line;
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task SourceChangesKeepWorkerEligibilityButNeverReuseBindingDecisions()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml source edits ");
        try
        {
            var root = directory.FullName;
            var intermediate = Path.Combine(root, "obj");
            var pages = new[] { "First.xaml", "Second.xaml" }.Select(name => Path.Combine(root, name)).ToArray();
            foreach (var path in pages) File.WriteAllText(path, Dictionary("Accent", "Red"));
            var model = Path.Combine(root, "PrivateModel.cs");
            File.WriteAllText(model, "class Model { public int Count => 1; }");
            var project = WriteProject(root, intermediate,
                Selected(pages[0], "First.xaml"), Selected(pages[1], "Second.xaml"),
                new XElement("Compile", new XAttribute("Include", model)));
            var definition = XDocument.Load(project);
            var task = definition.Descendants("WxsgPrepareNativeXaml").Single();
            task.SetAttributeValue("Sources", "@(Compile)");
            definition.Save(project);

            var baseline = await Build("no valid publication");
            var timestamp = File.GetLastWriteTimeUtc(model);
            File.WriteAllText(model, "class Model { public int Count => 2; }");
            File.SetLastWriteTimeUtc(model, timestamp);
            var body = await Build("C# sources changed");
            Assert.NotEqual(baseline.Shared, body.Shared);
            Assert.Equal(baseline.Worker, body.Worker);
            File.WriteAllText(model, "class Model { public int Total => 2; }");
            var rename = await Build("C# sources changed");
            Assert.NotEqual(body.Shared, rename.Shared);
            Assert.Equal(body.Worker, rename.Worker);

            // A dual-role source can drive a generator independently of C# parsing.
            task.SetAttributeValue("AdditionalFiles", model);
            definition.Save(project);
            var dual = await Build("generator inputs");
            Assert.NotEqual(rename.Worker, dual.Worker);
            File.WriteAllText(model, "class Model { public int Total => 3; }");
            var changed = await Build("generator inputs changed");
            Assert.NotEqual(dual.Worker, changed.Worker);
            task.SetAttributeValue("DefineConstants", "PRIVATE_FEATURE");
            definition.Save(project);
            var settings = await Build("project settings changed");
            Assert.NotEqual(changed.Worker, settings.Worker);
            var added = Path.Combine(root, "Extra.cs");
            File.WriteAllText(added, "class Extra { }");
            definition.Descendants("Compile").Single().AddAfterSelf(new XElement("Compile", new XAttribute("Include", added)));
            definition.Save(project);
            var membership = await Build("C# file list");
            Assert.NotEqual(settings.Worker, membership.Worker);
            definition.Descendants("SelectedPage").First().SetElementValue("TypedXamlActiveBranches", "true");
            definition.Save(project);
            var branches = await Build("XAML context changed");
            Assert.NotEqual(membership.Worker, branches.Worker);
            definition.Descendants("SelectedPage").First().SetElementValue("TypedXamlActiveBranches", "off");
            definition.Save(project);
            var invalid = await BuildTaskTestHost.Run(project, "Prepare");
            Assert.NotEqual(0, invalid.ExitCode);
            Assert.Contains("TX0304", invalid.Text);
            Assert.Contains("TypedXamlActiveBranches", invalid.Text);
            Assert.Contains("First.xaml", invalid.Text);

            async Task<(string Shared, string Worker)> Build(string reason)
            {
                var result = await BuildTaskTestHost.Run(project, "Prepare", "-p:TypedXamlBuildProfile=true");
                Assert.True(result.ExitCode == 0, result.Text);
                Assert.Contains("PreviousPageCount=0", result.Text);
                var profile = Assert.Single(result.Text.Split('\n'), line => line.Contains("Typed XAML build |"));
                Assert.Contains(reason, profile);
                Assert.Contains("2 pages, 0 reused, 2 regenerated", profile);
                Assert.DoesNotContain("PrivateModel", profile);
                Assert.DoesNotContain("PRIVATE_FEATURE", profile);
                var record = Directory.GetFiles(Path.Combine(intermediate, "wxsg", "native"), "publication_*.xml")
                    .Order(StringComparer.Ordinal).Last();
                var output = XDocument.Load(record).Root!;
                return (output.Attribute("SharedInputs")!.Value, output.Attribute("WorkerInputs")!.Value);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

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
            Assert.Equal(baseline, await Prepare(previousPages: 1));

            var timestamp = File.GetLastWriteTimeUtc(reference);
            File.WriteAllBytes(reference, [1, 2, 4]);
            File.SetLastWriteTimeUtc(reference, timestamp);
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(reference));
            var changedReference = await Prepare();
            Assert.NotEqual(baseline, changedReference);

            var definition = XDocument.Load(project);
            definition.Descendants("Reference").Single().SetElementValue("Aliases", "ModelAlias");
            definition.Save(project);
            Assert.NotEqual(changedReference, await Prepare("ModelAlias"));

            async Task<string> Prepare(string alias = "", int previousPages = 0)
            {
                var build = await BuildTaskTestHost.Run(project, "Prepare");
                Assert.True(build.ExitCode == 0, build.Text);
                var record = Directory.GetFiles(records, "publication_*.xml").Order(StringComparer.Ordinal).Last();
                var publication = XDocument.Load(record).Root!;
                var digest = (string)publication.Attribute("SharedInputs")!;
                Assert.Equal(64, digest.Length);
                Assert.Contains("RequestSharedInputs=" + digest, build.Text, StringComparison.Ordinal);
                Assert.Contains("PreviousPageCount=" + previousPages, build.Text, StringComparison.Ordinal);
                var retained = XDocument.Load((string)publication.Attribute("ContextManifestPath")!).Root!;
                Assert.Null(retained.Attribute(XName.Get("SharedInputs", "urn:typed-xaml:native-input-snapshot")));
                Assert.Equal(alias, retained.Element("References")!.Element("Item")!.Attribute("Aliases")?.Value ?? "");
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

            // Force the old one-digit folder collision for two revisions of a page.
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

            // WPF embeds the prepared path in its debug directives. A fresh build
            // of the same inputs must choose the same path as the incremental edit.
            var clean = Path.Combine(root, "fresh");
            var document = XDocument.Load(project);
            document.Descendants("WxsgPrepareNativeXaml").Single().SetAttributeValue("IntermediateDirectory", clean);
            document.Save(project);
            records = Path.Combine(clean, "wxsg", "native");
            var rebuilt = await Prepare(reused: false);
            Assert.Equal(Path.GetRelativePath(intermediate, edited[^1]), Path.GetRelativePath(clean, rebuilt[^1]));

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
                    new XAttribute("BuildProfile", "$(TypedXamlBuildProfile)"),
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
                new XElement("Words", new XAttribute("Include", text), new XElement("Path", "logical/words.txt"),
                    new XElement("NativeInputSHA256", "user value"), new XElement("Note", "Ångström & <東京>")));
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
            Assert.Equal(text, item.Attribute("Path")?.Value);
            var metadata = Assert.Single(item.Elements("Metadata"));
            Assert.Equal(("Path", "logical/words.txt"), (metadata.Attribute("Name")?.Value, metadata.Attribute("Value")?.Value));
            var request = XDocument.Load(Path.Combine(root, "captured request.xml"));
            var sent = Assert.Single(request.Root!.Element("AdditionalFiles")!.Elements("Item"));
            var digest = sent.Attribute(XName.Get("NativeInputSHA256", "urn:typed-xaml:native-input-snapshot"));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(text))), digest?.Value);
            digest!.Remove();
            Assert.Equal("user value", sent.Attribute("NativeInputSHA256")?.Value);
            Assert.Equal("Ångström & <東京>", sent.Attribute("Note")?.Value);
            Assert.True(XNode.DeepEquals(item, sent));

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

    [Fact]
    public async Task TogglingSharedDispatcherQueueDefineInvalidatesCacheAndUpdatesRestoredContext()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml shared queue cache ");
        try
        {
            var root = directory.FullName;
            var intermediate = Path.Combine(root, "obj");
            var records = Path.Combine(intermediate, "wxsg", "native");
            var first = Path.Combine(root, "Grid34.xaml");
            var second = Path.Combine(root, "Summary.xaml");
            File.WriteAllText(first, Grid34Page("Checkout.Loans", "yyyy-MM-dd", true));
            File.WriteAllText(second, Dictionary("Accent", "Gold"));

            var worker = CreateCandidateWorker(root);
            var taskAssembly = Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
            var project = Path.Combine(root, "Prepare.proj");
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgPrepareNativeXaml"), new XAttribute("AssemblyFile", taskAssembly)),
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgRestoreNativeAdditionalFiles"), new XAttribute("AssemblyFile", taskAssembly)),
                new XElement("PropertyGroup",
                    new XElement("TestDefines", "TRACE;DEBUG;TYPED_XAML_ENABLED"),
                    new XElement("TestDefines", new XAttribute("Condition", "'$(UseSharedQueue)' == 'true'"),
                        "$(TestDefines);TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE")),
                new XElement("ItemGroup", Selected(first, "Grid34.xaml"), Selected(second, "Summary.xaml")),
                new XElement("Target", new XAttribute("Name", "Prepare"),
                    new XElement("WxsgPrepareNativeXaml",
                        new XAttribute("Pages", "@(SelectedPage)"),
                        new XAttribute("CompilerAssembly", worker),
                        new XAttribute("ProjectDirectory", root),
                        new XAttribute("IntermediateDirectory", intermediate),
                        new XAttribute("AssemblyName", "Prepare"),
                        new XAttribute("ProjectName", "Prepare"),
                        new XAttribute("DirectBindings", "true"),
                        new XAttribute("DefineConstants", "$(TestDefines)"),
                        new XAttribute("TimeoutSeconds", WorkerTimeoutSeconds),
                        new XElement("Output", new XAttribute("TaskParameter", "PreparationSkipped"), new XAttribute("PropertyName", "Reused")),
                        new XElement("Output", new XAttribute("TaskParameter", "PreparedPages"), new XAttribute("ItemName", "Prepared")),
                        new XElement("Output", new XAttribute("TaskParameter", "ContextSources"), new XAttribute("ItemName", "ContextCode"))),
                    new XElement("WxsgRestoreNativeAdditionalFiles",
                        new XAttribute("ForwardedSources", "@(ContextCode)"),
                        new XAttribute("ProjectDirectory", root),
                        new XAttribute("ParentProjectName", "Prepare"),
                        new XAttribute("AssemblyName", "Prepare"),
                        new XElement("Output", new XAttribute("TaskParameter", "DefineConstants"), new XAttribute("PropertyName", "RestoredDefines")),
                        new XElement("Output", new XAttribute("TaskParameter", "DirectBindings"), new XAttribute("PropertyName", "RestoredDirect"))),
                    new XElement("Message", new XAttribute("Importance", "high"),
                        new XAttribute("Text", "Reused=$(Reused) Direct=$(RestoredDirect) Defines=[$(RestoredDefines)]")))).Save(project);

            const string baselineDefines = "TRACE;DEBUG;TYPED_XAML_ENABLED";
            const string sharedQueueDefines = "TRACE;DEBUG;TYPED_XAML_ENABLED;TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE";

            var firstRun = await RunStep(useSharedQueue: false, baselineDefines, expectedReused: false);
            var unchanged = await RunStep(useSharedQueue: false, baselineDefines, expectedReused: true);
            Assert.Equal(firstRun, unchanged);

            var enabled = await RunStep(useSharedQueue: true, sharedQueueDefines, expectedReused: false);
            Assert.NotEqual(firstRun, enabled);

            var disabled = await RunStep(useSharedQueue: false, baselineDefines, expectedReused: false);
            Assert.Equal(firstRun, disabled);

            // Editing 3.4 DataGrid/Column attributes invalidates the edited page while keeping the sibling object.
            var beforeEdit = ReadPages(Directory.GetFiles(records, "publication_*.xml").Order(StringComparer.Ordinal).Last());
            File.WriteAllText(first, Grid34Page("Checkout.LoansV2", "dd/MM/yyyy", false));
            var edited = await RunStep(useSharedQueue: false, baselineDefines, expectedReused: false);
            Assert.Equal(firstRun, edited);
            var afterEdit = ReadPages(Directory.GetFiles(records, "publication_*.xml").Order(StringComparer.Ordinal).Last());
            Assert.NotEqual(beforeEdit[0], afterEdit[0]);
            Assert.Equal(beforeEdit[1], afterEdit[1]);
            Assert.Contains("Checkout.LoansV2", File.ReadAllText(afterEdit[0]), StringComparison.Ordinal);
            Assert.Contains("dd/MM/yyyy", File.ReadAllText(afterEdit[0]), StringComparison.Ordinal);

            async Task<string> RunStep(bool useSharedQueue, string expectedDefines, bool expectedReused)
            {
                var build = await BuildTaskTestHost.Run(project, "Prepare",
                    $"-p:UseSharedQueue={useSharedQueue.ToString().ToLowerInvariant()}");
                Assert.True(build.ExitCode == 0, build.Text);
                Assert.Contains($"Reused={expectedReused} Direct=True Defines=[{expectedDefines}]", build.Text, StringComparison.OrdinalIgnoreCase);
                var record = Directory.GetFiles(records, "publication_*.xml").Order(StringComparer.Ordinal).Last();
                return (string)XDocument.Load(record).Root!.Attribute("SharedInputs")!;
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string Grid34Page(string layoutKey, string format, bool showValidation) =>
        $"""
        <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     x:Class="Prepare.Grid34">
          <DataGrid RememberLayout="{layoutKey}" ShowValidation="{showValidation}">
            <Column Bind="Equipment" Searchable="True" Sort="Ascending" />
            <Column Bind="Due" Format="{format}" Editable="True" />
          </DataGrid>
        </UserControl>
        """;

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
            if (request.Element("AdditionalFiles")?.HasElements == true)
                File.Copy(args[0], Path.Combine(project, "captured request.xml"), overwrite: true);
            var faultPath = Path.Combine(project, "candidate fault");
            var fault = File.Exists(faultPath) ? File.ReadAllText(faultPath) : "";
            var originals = request.Element("Pages")!.Elements("Item").ToArray();
            if (originals.Length < 2) return 5;
            var candidate = args[2];
            Directory.CreateDirectory(candidate);
            XNamespace snapshot = "urn:typed-xaml:native-input-snapshot";
            System.Console.WriteLine("PreviousPageCount=" + originals.Count(page => page.Attribute(snapshot + "PreviousSupport") != null));
            var result = new XElement("NativeOutputs", new XAttribute("BindingContext", new string('A', 64)));
            foreach (var original in originals.Take(fault == "omit" ? 1 : originals.Length))
            {
                var input = (string)original.Attribute("Path")!;
                var path = Path.Combine(candidate, Path.GetFileName(input));
                // Declare both outputs, but leave the second file missing. The first
                // page must stay in staging even though its new contents are valid.
                if (fault != "missing" || original != originals[1]) File.Copy(input, path);
                result.Add(new XElement("Page", new XAttribute("Path", path), new XAttribute("OriginalPath", input),
                    new XAttribute("BindingSupport", "None"),
                    new XAttribute("InputHash", original.Attribute(XName.Get("NativeInputSHA256", "urn:typed-xaml:native-input-snapshot"))!.Value),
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
