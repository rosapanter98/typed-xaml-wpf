using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class NativeRetirementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetirementLeavesNoEmptyStorage(bool exists)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml retire ");
        try
        {
            var project = Path.Combine(directory.FullName, "App.csproj");
            var storage = Path.Combine(directory.FullName, "obj", "wxsg");
            if (exists) Directory.CreateDirectory(storage);
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgRetireNativePublication"),
                    new XAttribute("AssemblyFile", Path.Combine(System.AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll"))),
                new XElement("Target", new XAttribute("Name", "Retire"),
                    new XElement("WxsgRetireNativePublication", new XAttribute("ProjectDirectory", directory.FullName),
                        new XAttribute("IntermediateDirectory", "obj"), new XAttribute("ProjectName", "App"),
                        new XAttribute("AssemblyName", "App")))).Save(project);
            var result = await BuildTaskTestHost.Run(project, "Retire");
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.False(Directory.Exists(storage));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanAfterRenameProtectsOtherProjectsSharingTheDirectory(bool oldProjectStillExists)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml clean ");
        try
        {
            var project = Path.Combine(directory.FullName, "Renamed.csproj");
            var intermediate = Path.Combine(directory.FullName, "obj");
            var storage = Directory.CreateDirectory(Path.Combine(intermediate, "wxsg")).FullName;
            var manifest = Path.Combine(storage, "native.inputs.xml");
            new XElement("NativeCompilation",
                new XAttribute("ProjectDirectory", directory.FullName), new XAttribute("IntermediateDirectory", intermediate),
                new XAttribute("ProjectName", "Original"), new XAttribute("AssemblyName", "Original.Assembly")).Save(manifest);
            var oldOutput = Path.Combine(storage, "native.context.g.cs");
            File.WriteAllText(oldOutput, "// generated for Original");
            var lease = Path.Combine(storage, "native.mutation.lock");
            File.WriteAllBytes(lease, []);
            var otherOutput = Path.Combine(intermediate, "other-task.txt");
            File.WriteAllText(otherOutput, "keep");
            if (oldProjectStillExists) File.WriteAllText(Path.Combine(directory.FullName, "Original.csproj"), "<Project />");

            var assembly = Path.Combine(System.AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgRetireNativePublication"), new XAttribute("AssemblyFile", assembly)),
                new XElement("Target", new XAttribute("Name", "Clean"),
                    new XElement("WxsgRetireNativePublication", new XAttribute("ProjectDirectory", directory.FullName),
                        new XAttribute("IntermediateDirectory", intermediate), new XAttribute("ProjectName", "Renamed"),
                        new XAttribute("AssemblyName", "Renamed.Assembly")))).Save(project);

            var result = await BuildTaskTestHost.Run(project, "Clean");
            if (oldProjectStillExists)
            {
                Assert.NotEqual(0, result.ExitCode);
                Assert.Contains("TX0306", result.Text);
                Assert.Contains("belongs to a different project", result.Text);
                Assert.Equal("// generated for Original", File.ReadAllText(oldOutput));
                Assert.DoesNotContain("MSB4018", result.Text);
                Assert.True(File.Exists(manifest));
            }
            else
            {
                Assert.True(result.ExitCode == 0, result.Text);
                Assert.False(File.Exists(manifest));
                Assert.False(File.Exists(oldOutput));
            }
            Assert.False(File.Exists(lease));
            Assert.Equal("keep", File.ReadAllText(otherOutput));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
