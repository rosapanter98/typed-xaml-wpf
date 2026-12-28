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
    public async Task ValidatesOnlyUsedFormatsAndAllowsTranslatedReorderingRepetitionAndLiteralBraces()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows desktop targeting pack.");
        var directory = Directory.CreateTempSubdirectory("typed xaml formats ");
        try
        {
            static XElement Use(string page, string key) => new("_WxsgNativeLocalizedFormats",
                new XAttribute("Include", page), new XElement("BaseName", "App.Strings"),
                new XElement("ResourceKey", key), new XElement("Arguments", "2"));
            var project = WriteProject(directory, new XElement("ItemGroup",
                Use("View.xaml", "Due.Today"), Use("List.xaml", "Due.Today"), Use("List.xaml", "Overdue"),
                Use("List.xaml", "Remaining"), Use("List.xaml", "Count")));
            var root = Path.GetDirectoryName(project)!;
            var satellite = Path.Combine(root, "Strings.de.resx");
            const string original = """
                <root>
                  <data name="Due.Today"><value>Due {0,-5:N2} on {1:d}</value></data>
                  <data name="Overdue"><value>Overdue {0} {1}</value></data>
                  <data name="Remaining"><value>Remaining {0} {1}</value></data>
                  <data name="Count"><value>Count {0} {1}</value></data>
                  <data name="Literal"><value>Do not format {this}</value></data>
                </root>
                """;
            File.WriteAllText(Path.Combine(root, "Strings.resx"), original);
            // Another catalog has the same keys, but no formatted usages.
            File.WriteAllText(Path.Combine(root, "Other.resx"), original);
            File.WriteAllText(Path.Combine(root, "Other.de.resx"), original.Replace("{0}", "{2}", StringComparison.Ordinal));
            File.WriteAllText(satellite, """
                <root>
                  <data name="Due.Today"><value>Am {1:d} {{Summe}} {{{0, 8:N2}}} / {0}</value></data>
                  <data name="Overdue"><value>Überfällig {1}</value></data>
                  <data name="Remaining"><value>Rest {0} {1} {2}</value></data>
                  <data name="Count"><value>Wert {0} {1</value></data>
                  <data name="Literal"><value>{Freitext}</value></data>
                </root>
                """);
            var check = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-restore", "-clp:NoSummary");
            Assert.True(check.ExitCode == 0, check.Text);
            var warnings = check.Text.Split('\n').Where(line => line.Contains("warning TX0244", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, warnings.Length);
            Assert.Contains(warnings, line => line.Contains("Strings.de.resx(3,1)") && line.Contains("'Overdue'") && line.Contains("{0}"));
            Assert.Contains(warnings, line => line.Contains("Strings.de.resx(4,1)") && line.Contains("'Remaining'") && line.Contains("{2}"));
            Assert.Contains(warnings, line => line.Contains("Strings.de.resx(5,1)") && line.Contains("'Count'"));

            File.WriteAllText(satellite, original.Replace("{0,-5:N2}", "{99999999999999999999999999}", StringComparison.Ordinal)
                .Replace("Count {0}", "Count {0,20000000}", StringComparison.Ordinal));
            var strict = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-p:WarningsAsErrors=TX0244", "-clp:NoSummary");
            Assert.NotEqual(0, strict.ExitCode);
            var errors = strict.Text.Split('\n').Where(line => line.Contains("error TX0244")).ToArray();
            Assert.Equal(2, errors.Length);
            Assert.Contains(errors, line => line.Contains("'Due.Today'"));
            Assert.Contains(errors, line => line.Contains("'Count'"));
            File.WriteAllText(satellite, original);
            var fixedBuild = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-p:WarningsAsErrors=TX0244");
            Assert.True(fixedBuild.ExitCode == 0, fixedBuild.Text);
            Assert.DoesNotContain("TX0244", fixedBuild.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ChecksArityOfNeutralFormatsEvenWithoutAnExistingSatellite()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows desktop targeting pack.");
        var directory = Directory.CreateTempSubdirectory("typed xaml neutral format ");
        try
        {
            var project = WriteProject(directory, new XElement("ItemGroup",
                new XElement("_WxsgNativeLocalizedFormats", new XAttribute("Include", "View.xaml"),
                    new XElement("BaseName", "App.Strings"), new XElement("ResourceKey", "Title"), new XElement("Arguments", 1))));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(project)!, "Strings.resx"), TitleOnly);
            var baseline = await BuildTaskTestHost.Run(project, "PrepareResources", "-restore");
            Assert.True(baseline.ExitCode == 0, baseline.Text);
            Assert.DoesNotContain("TX0244", baseline.Text, StringComparison.Ordinal);
            var check = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-clp:NoSummary");
            Assert.True(check.ExitCode == 0, check.Text);
            var line = Assert.Single(check.Text.Split('\n').Where(s => s.Contains("warning TX0244", StringComparison.Ordinal)));
            Assert.Contains("Strings.resx", line, StringComparison.Ordinal);
            Assert.Contains("{0}", line, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task MissingFormattedNeutralStringIsCheckedOnIncrementalBuildsOnlyWhenEnabled()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows desktop targeting pack.");
        var directory = Directory.CreateTempSubdirectory("typed xaml missing format ");
        try
        {
            static XElement Use(string source) => new("_WxsgNativeLocalizedFormats", new XAttribute("Include", "View.xaml"),
                new XElement("BaseName", source), new XElement("ResourceKey", "Due.Today"), new XElement("Arguments", 1));
            var project = WriteProject(directory, new XElement("ItemGroup", Use("App.Strings"), Use("External.Strings")));
            var root = Path.GetDirectoryName(project)!;
            var neutral = Path.Combine(root, "Strings.resx");
            const string valid = """<root><data name="Due.Today"><value>{0}</value></data></root>""";
            File.WriteAllText(neutral, valid);
            File.WriteAllText(Path.Combine(root, "Other.resx"), valid);
            const string strict = "-p:WarningsAsErrors=TX0244";
            var baseline = await BuildTaskTestHost.Run(project, "PrepareResources", "-restore", Enable, strict);
            Assert.True(baseline.ExitCode == 0, baseline.Text);
            File.WriteAllText(neutral, "<root/>");
            var disabled = await BuildTaskTestHost.Run(project, "PrepareResources", strict);
            Assert.True(disabled.ExitCode == 0, disabled.Text);
            var missing = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, strict, "-clp:NoSummary");
            Assert.NotEqual(0, missing.ExitCode);
            var error = Assert.Single(missing.Text.Split('\n').Where(line => line.Contains("error TX0244")));
            Assert.Contains("Strings.resx(1,1)", error);
            Assert.Contains("'Due.Today'", error);
            var ignored = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, strict, "-p:NoWarn=TX0244");
            Assert.True(ignored.ExitCode == 0, ignored.Text);
            File.WriteAllText(neutral, """
                <root>
                  <data name="Due.Today" type="System.String, mscorlib"><value>Due {0:d}</value></data>
                </root>
                """);
            var repaired = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, strict);
            Assert.True(repaired.ExitCode == 0, repaired.Text);
        }
        finally { directory.Delete(recursive: true); }
    }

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
            var project = WriteProject(directory, new XElement("ItemGroup",
                new XElement("_WxsgNativeLocalizedFormats", new XAttribute("Include", "View.xaml"),
                    new XElement("BaseName", "App.Strings"), new XElement("ResourceKey", "Help"), new XElement("Arguments", 1))));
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

            var check = await BuildTaskTestHost.Run(project, "PrepareResources", Enable, "-restore", "-clp:NoSummary");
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
