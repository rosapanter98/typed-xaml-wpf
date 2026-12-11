using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Wxsg.Tests;

public sealed class NativePageSelectionTests
{
    [Fact]
    public async Task SelectsEditorHeldPageAndReusesUnchangedManifest()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml selection ");
        try
        {
            var page = Path.Combine(directory.FullName, "Loan editor.xaml");
            File.WriteAllText(page, """
                <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                      xmlns:tx="urn:typed-xaml" x:Class="Checkout.Editor">
                    <TextBlock Text="{tx:Bind Title}" />
                </Page>
                """);
            var manifest = Path.Combine(directory.FullName, "obj", "selection.txt");
            var project = Path.Combine(directory.FullName, "Select.proj");
            var assembly = Path.Combine(AppContext.BaseDirectory, "XamlToCSharpGenerator.Build.Tasks.dll");
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgSelectXaml"), new XAttribute("AssemblyFile", assembly)),
                new XElement("Target", new XAttribute("Name", "Select"),
                    new XElement("WxsgSelectXaml", new XAttribute("Pages", page), new XAttribute("NativeConstruction", "true"),
                        new XAttribute("DefaultCompile", "auto"), new XAttribute("ProjectDirectory", directory.FullName),
                        new XAttribute("IntermediateDirectory", Path.GetDirectoryName(manifest)!), new XAttribute("ManifestFile", manifest),
                        new XElement("Output", new XAttribute("TaskParameter", "SelectedPages"), new XAttribute("ItemName", "Selected")),
                        new XElement("Output", new XAttribute("TaskParameter", "SelectionChanged"), new XAttribute("PropertyName", "Changed"))),
                    new XElement("Message", new XAttribute("Importance", "high"), new XAttribute("Text", "Selected=[@(Selected)]")),
                    new XElement("Message", new XAttribute("Importance", "high"), new XAttribute("Text", "SelectionChanged=$(Changed)")))).Save(project);

            using var editor = File.Open(page, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            var first = await BuildTaskTestHost.Run(project, "Select");
            Assert.True(first.ExitCode == 0, first.Text);
            Assert.Contains($"Selected=[{page}]", first.Text);
            Assert.Contains("SelectionChanged=True", first.Text, StringComparison.OrdinalIgnoreCase);

            // Hold the manifest read-only so even a rewrite with identical bytes would fail.
            using var reader = File.Open(manifest, FileMode.Open, FileAccess.Read, FileShare.Read);
            var second = await BuildTaskTestHost.Run(project, "Select");
            Assert.True(second.ExitCode == 0, second.Text);
            Assert.Contains("SelectionChanged=False", second.Text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
