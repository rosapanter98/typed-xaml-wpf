using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Wxsg.Tests;

public sealed class NativePageSelectionTests
{
    [Theory]
    [InlineData("true")]
    [InlineData("auto")]
    public async Task KeepsClasslessWpfPagesNativeButChecksCompactViewsWithoutCompanions(string mode)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml classless ");
        try
        {
            const string ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            File.WriteAllText(Path.Combine(directory.FullName, "Stock.xaml"),
                $"<Page xmlns='{ns}' xmlns:local='clr-namespace:Example'><Grid><local:Cell Row='1'/></Grid></Page>");
            const string x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var name in new[] { "MainWindow", "OptOut" })
            {
                File.WriteAllText(Path.Combine(directory.FullName, name + ".xaml"),
                    $"<Window xmlns='{ns}' xmlns:x='{x}'><Grid/></Window>");
                File.WriteAllText(Path.Combine(directory.FullName, name + ".xaml.cs"),
                    $"public partial class {name} : System.Windows.Window {{ }}");
            }
            File.WriteAllText(Path.Combine(directory.FullName, "Compact.xaml"), "<UserControl/>");
            File.WriteAllText(Path.Combine(directory.FullName, "Typed.xaml"),
                $"<Page xmlns='{ns}'><TextBlock Text='{{tx:Bind Title}}'/></Page>");
            var project = Path.Combine(directory.FullName, "Select.proj");
            var assembly = Path.Combine(AppContext.BaseDirectory, "XamlToCSharpGenerator.Build.Tasks.dll");
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgSelectXaml"), new XAttribute("AssemblyFile", assembly)),
                new XElement("ItemGroup",
                    new XElement("Page", new XAttribute("Include", "Stock.xaml;Compact.xaml;Typed.xaml;MainWindow.xaml")),
                    new XElement("Page", new XAttribute("Include", "OptOut.xaml"), new XElement("TypedXamlCompile", false))),
                new XElement("Target", new XAttribute("Name", "Select"),
                    new XElement("WxsgSelectXaml", new XAttribute("Pages", "@(Page)"),
                        new XAttribute("DefaultCompile", mode), new XAttribute("ProjectDirectory", directory.FullName),
                        new XAttribute("Compact", true), new XAttribute("ImplicitProperties", true),
                        new XElement("Output", new XAttribute("TaskParameter", "SelectedPages"), new XAttribute("ItemName", "Selected")),
                        new XElement("Output", new XAttribute("TaskParameter", "ClasslessPages"), new XAttribute("ItemName", "Native"))),
                    new XElement("Message", new XAttribute("Importance", "high"),
                        new XAttribute("Text", "Native=[@(Native)] Selected=[@(Selected)]")))).Save(project);

            var result = await BuildTaskTestHost.Run(project, "Select");
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.Contains("Native=[Stock.xaml] Selected=[Compact.xaml;Typed.xaml;MainWindow.xaml]", result.Text);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
                    new XElement("WxsgSelectXaml", new XAttribute("Pages", page),
                        new XAttribute("DefaultCompile", "auto"), new XAttribute("ProjectDirectory", directory.FullName),
                        new XAttribute("ManifestFile", manifest),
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
