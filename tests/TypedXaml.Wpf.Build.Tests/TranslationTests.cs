using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class TranslationTests
{
    private const string Enable = "-p:TypedXamlCheckTranslations=true";
    private const string TitleOnly = """<root><data name="Title"><value>Title</value></data></root>""";

    [Fact]
    public async Task ChecksOnlyPairedEmbeddedStringsAndTracksLinkedEditsAndRemovals()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows desktop targeting pack.");
        var directory = Directory.CreateTempSubdirectory("typed xaml translations ");
        try
        {
            var project = WriteProject(directory, new XElement("ItemGroup",
                new XElement("EmbeddedResource", new XAttribute("Update", "Strings.es.resx"), new XAttribute("WithCulture", false)),
                new XElement("EmbeddedResource", new XAttribute("Include", "../Export.it.resx"), new XAttribute("Link", "Strings.it.resx")),
                new XElement("EmbeddedResource", new XAttribute("Update", "Custom.pt.resx"), new XAttribute("LogicalName", "App.Strings.pt.resources")),
                new XElement("EmbeddedResource", new XAttribute("Remove", "Strings.fr.resx"))));
            var root = Path.GetDirectoryName(project)!;
            var linked = Path.Combine(directory.FullName, "Export.it.resx");
            var german = Path.Combine(root, "Strings.de.resx");
            var norwegian = Path.Combine(root, "Strings.nb-NO.resx");
            var portuguese = Path.Combine(root, "Custom.pt.resx");
            File.WriteAllText(Path.Combine(root, "Strings.resx"), """
                <root>
                  <data name="Title"><value>Title</value></data>
                  <data name="Save" type="System.String, mscorlib"><value>Save</value></data>
                  <data name="Count" type="System.Int32, mscorlib"><value>42</value></data>
                  <data name="Logo" type="System.Byte[], mscorlib"><value>AAE=</value></data>
                  <data name=">>button.Name"><value>button</value></data>
                  <metadata name="Developer"><value>Internal</value></metadata>
                </root>
                """);
            File.WriteAllText(german, """
                <root>
                  <data name="Title"><value>Titel</value></data>
                </root>
                """);
            File.WriteAllText(norwegian, """
                <root><data name="Save"><value>Lagre</value></data><data name="title"><value>Tittel</value></data></root>
                """);
            File.WriteAllText(linked, TitleOnly);
            File.WriteAllText(portuguese, TitleOnly);
            File.WriteAllText(Path.Combine(root, "Strings.es.resx"), TitleOnly);
            File.WriteAllText(Path.Combine(root, "Strings.fr.resx"), TitleOnly);
            var other = Directory.CreateDirectory(Path.Combine(root, "Other"));
            File.WriteAllText(Path.Combine(other.FullName, "Strings.de.resx"), TitleOnly);

            var baseline = await BuildTaskTestHost.Run(project, "PrepareResources", "-restore");
            Assert.True(baseline.ExitCode == 0, baseline.Text);
            Assert.DoesNotContain("TX0244", baseline.Text, StringComparison.Ordinal);

            var check = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-clp:NoSummary");
            Assert.True(check.ExitCode == 0, check.Text);
            var warnings = check.Text.Split('\n').Where(line => line.Contains("warning TX0244", StringComparison.Ordinal)).ToArray();
            Assert.Equal(4, warnings.Length);
            Assert.Contains(warnings, w => w.Contains("Strings.de.resx(3,1)") && w.Contains("'de'") && w.Contains("'Save'"));
            Assert.Contains(warnings, w => w.Contains("Strings.nb-NO.resx") && w.Contains("'nb-NO'") && w.Contains("'Title'"));
            Assert.Contains(warnings, w => w.Contains("Export.it.resx") && w.Contains("'it'") && w.Contains("'Save'"));
            Assert.Contains(warnings, w => w.Contains("Custom.pt.resx") && w.Contains("'pt'") && w.Contains("'Save'"));

            File.Delete(german);
            File.Delete(norwegian);
            File.Delete(portuguese);
            File.WriteAllText(linked, """
                <root><data name="Title"><value>Titolo</value></data><data name="Save"><value>Salva</value></data></root>
                """);
            var fixedBuild = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-p:WarningsAsErrors=TX0244");
            Assert.True(fixedBuild.ExitCode == 0, fixedBuild.Text);
            Assert.DoesNotContain("TX0244", fixedBuild.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task UsesUniqueCaseInsensitiveResourceNamesWithoutCombiningDistinctSetsOrKeys()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows desktop targeting pack.");
        var directory = Directory.CreateTempSubdirectory("typed xaml translations ");
        try
        {
            static XElement Alias(string path, string name) => new("EmbeddedResource",
                new XAttribute("Update", path), new XAttribute("LogicalName", name));
            var project = WriteProject(directory, new XElement("ItemGroup",
                Alias("Names.de.resx", "App.names.de.RESOURCES"),
                Alias("Other.resx", "App.Other.RESOURCES"),
                Alias("First.resx", "App.Both.resources"),
                Alias("First.de.resx", "App.Both.de.resources"),
                Alias("Second.resx", "App.both.resources"),
                Alias("Second.de.resx", "App.both.de.resources"),
                Alias("Caps.resx", "App.Suffix.RESOURCES"),
                Alias("Caps.de.resx", "App.Suffix.de.RESOURCES"),
                Alias("Bucket.de.resx", "App.bucket.de.resources"),
                Alias("Collision.de.resx", "App.BUCKET.de.resources")));
            var root = Path.GetDirectoryName(project)!;
            foreach (var file in new[] { "Names", "Other", "First", "First.de", "Bucket", "Suffix", "Suffix.de" })
                File.WriteAllText(Path.Combine(root, file + ".resx"), TitleOnly);
            const string otherKey = """<root><data name="title"><value>Titel</value></data></root>""";
            foreach (var file in new[] { "Names.de", "Other.de", "Second", "Second.de", "Bucket.de", "Collision.de", "Caps", "Caps.de" })
                File.WriteAllText(Path.Combine(root, file + ".resx"), otherKey);

            var check = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-restore", "-clp:NoSummary");
            Assert.True(check.ExitCode == 0, check.Text);
            var warnings = check.Text.Split('\n').Where(line => line.Contains("warning TX0244", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, warnings.Length);
            Assert.Contains(warnings, warning => warning.Contains("Names.de.resx") && warning.Contains("'Title'"));
            Assert.Contains(warnings, warning => warning.Contains("Other.de.resx") && warning.Contains("'Title'"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ChecksFileBackedStringsInEitherCultureAndSkipsBinaryFileReferences()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows desktop targeting pack.");
        var directory = Directory.CreateTempSubdirectory("typed xaml translations ");
        try
        {
            var project = WriteProject(directory, new XElement("PropertyGroup", new XElement("TypedXamlCheckTranslations", true)));
            var root = Path.GetDirectoryName(project)!;
            const string fileRef = "System.Resources.ResXFileRef, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
            const string core = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
            File.WriteAllText(Path.Combine(root, "help.txt"), "Help");
            File.WriteAllText(Path.Combine(root, "greeting;formal.txt"), "Hallo");
            File.WriteAllText(Path.Combine(root, "Strings.resx"), $"""
                <root>
                  <data name="Greeting"><value>Hello</value></data>
                  <data name="Help" type="{fileRef}"><value>help.txt;System.String, {core};utf-8</value></data>
                  <data name="Binary" type="{fileRef}"><value>help.txt;System.Byte[], {core}</value></data>
                </root>
                """);
            File.WriteAllText(Path.Combine(root, "Strings.de.resx"), $"""
                <root>
                  <data name="Greeting" type="{fileRef}"><value>"greeting;formal.txt";System.String, {core};utf-8</value></data>
                </root>
                """);

            var check = await BuildTaskTestHost.Run(project, "PrepareResources", "-restore", "-clp:NoSummary");
            Assert.True(check.ExitCode == 0, check.Text);
            var warning = Assert.Single(check.Text.Split('\n').Where(line => line.Contains("warning TX0244", StringComparison.Ordinal)));
            Assert.Contains("'Help'", warning, StringComparison.Ordinal);
            Assert.Contains("Strings.de.resx", warning, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task SupportsPromotionAndSuppressionOnIncrementalBuilds()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows desktop targeting pack.");
        var directory = Directory.CreateTempSubdirectory("typed xaml translations ");
        try
        {
            var project = WriteProject(directory, new XElement("PropertyGroup", new XElement("TypedXamlCheckTranslations", true)));
            var root = Path.GetDirectoryName(project)!;
            File.WriteAllText(Path.Combine(root, "Strings.resx"), TitleOnly);
            File.WriteAllText(Path.Combine(root, "Strings.de.resx"), "<root/>");

            var strict = await BuildTaskTestHost.Run(project, "PrepareResources", "-restore", "-p:WarningsAsErrors=TX0244");
            Assert.NotEqual(0, strict.ExitCode);
            Assert.Contains("error TX0244", strict.Text, StringComparison.Ordinal);

            const string allErrors = "-p:TreatWarningsAsErrors=true";
            var exempt = await BuildTaskTestHost.Run(project, "PrepareResources", allErrors, "-p:WarningsNotAsErrors=TX0244");
            Assert.True(exempt.ExitCode == 0, exempt.Text);
            Assert.Contains("warning TX0244", exempt.Text, StringComparison.Ordinal);

            var suppressed = await BuildTaskTestHost.Run(project, "PrepareResources", allErrors, "-p:NoWarn=tx0244");
            Assert.True(suppressed.ExitCode == 0, suppressed.Text);
            Assert.DoesNotContain("TX0244", suppressed.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string WriteProject(DirectoryInfo directory, XElement settings)
    {
        var project = Path.Combine(directory.CreateSubdirectory("App").FullName, "App.csproj");
        var targets = Path.Combine(AppContext.BaseDirectory, "targets", "TypedXaml.Wpf.Build.targets");
        new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("TargetFramework", "net10.0-windows"),
                new XElement("UseWPF", true),
                new XElement("TypedXamlEnabled", true),
                new XElement("NuGetAudit", false),
                new XElement("_WxsgPackagedTaskAssembly", Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll"))),
            settings, new XElement("Import", new XAttribute("Project", targets))).Save(project);
        return project;
    }
}
