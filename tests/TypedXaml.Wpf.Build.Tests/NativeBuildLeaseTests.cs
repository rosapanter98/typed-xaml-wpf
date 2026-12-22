using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class NativeBuildLeaseTests
{
    private const string LeaseName = "typed-xaml.build.lock";

    [Fact]
    public async Task ConflictWithinOneBuildNamesTheDifferingGlobalProperties()
    {
        await InProject(async (project, _) =>
        {
            var result = await BuildTaskTestHost.Run(project, "Twice");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("error TX0315: The intermediate output directory is already in use by another build.", result.Text,
                StringComparison.Ordinal);
            Assert.Contains("different global properties: Flavor.", result.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("private-value", result.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DisabledProjectWithoutTypedXamlOutputDoesNotReserveTheDirectory()
    {
        await InProject(async (project, intermediate) =>
        {
            var result = await BuildTaskTestHost.Run(project, "Disabled");
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.False(File.Exists(Path.Combine(intermediate, LeaseName)));

            // An earlier enabled build leaves files that a disabled build must still protect.
            var storage = Directory.CreateDirectory(Path.Combine(intermediate, "wxsg")).FullName;
            File.WriteAllText(Path.Combine(storage, "native.inputs.xml"), "<NativeCompilation />");
            result = await BuildTaskTestHost.Run(project, "Disabled");
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.True(File.Exists(Path.Combine(intermediate, LeaseName)));

            // Once they are gone, the leftover lock file and directory reserve nothing.
            File.Delete(Path.Combine(storage, "native.inputs.xml"));
            result = await BuildTaskTestHost.Run(project, "DisabledTwice");
            Assert.True(result.ExitCode == 0, result.Text);
        });
    }

    [Fact]
    public async Task ActiveBuildIsStillRejectedAfterTheBriefWait()
    {
        await InProject(async (project, intermediate) =>
        {
            Directory.CreateDirectory(intermediate);
            using (new FileStream(Path.Combine(intermediate, LeaseName), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                var rejected = await BuildTaskTestHost.Run(project, "Acquire");
                Assert.NotEqual(0, rejected.ExitCode);
                Assert.Contains("error TX0315:", rejected.Text, StringComparison.Ordinal);
            }
            var accepted = await BuildTaskTestHost.Run(project, "Acquire");
            Assert.True(accepted.ExitCode == 0, accepted.Text);
        });
    }

    private static async Task InProject(Func<string, string, Task> check)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml lease ");
        try
        {
            var project = Path.Combine(directory.FullName, "Shared.csproj");
            var intermediate = Path.Combine(directory.FullName, "obj");
            XElement Acquire(string enabled) => new("WxsgAcquireIntermediateLease",
                new XAttribute("ProjectFile", project), new XAttribute("IntermediateDirectory", intermediate),
                new XAttribute("Enabled", enabled));
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgAcquireIntermediateLease"),
                    new XAttribute("AssemblyFile", Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll"))),
                new XElement("Target", new XAttribute("Name", "Acquire"), Acquire("true")),
                new XElement("Target", new XAttribute("Name", "Disabled"), Acquire("false")),
                new XElement("Target", new XAttribute("Name", "DisabledTwice"), Acquire("false"),
                    new XElement("MSBuild", new XAttribute("Projects", project), new XAttribute("Targets", "Disabled"),
                        new XAttribute("Properties", "Flavor=other"))),
                new XElement("Target", new XAttribute("Name", "Twice"), Acquire("true"),
                    new XElement("MSBuild", new XAttribute("Projects", project), new XAttribute("Targets", "Acquire"),
                        new XAttribute("Properties", "Flavor=private-value")))).Save(project);
            await check(project, intermediate);
        }
        finally { directory.Delete(recursive: true); }
    }
}
