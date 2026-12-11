using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Wxsg.Tests;

public sealed class NativeResourceCatalogTests
{
    [Fact]
    public async Task NonNeutralImplementationOffersConstantEvidenceButNoPackDictionaryCatalog()
    {
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("typed xaml theme catalog ");
        try
        {
            var root = directory.FullName;
            var themeProject = Path.Combine(root, "Theme.csproj");
            var themeAssembly = Path.Combine(root, "bin", "Debug", "net10.0-windows", "ThemeLibrary.dll");
            var keys = Path.Combine(root, "Keys.cs");
            File.WriteAllText(themeProject, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0-windows</TargetFramework>
                    <UseWPF>true</UseWPF>
                    <AssemblyName>ThemeLibrary</AssemblyName>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(root, "Palette.xaml"), """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Color x:Key="Accent">Coral</Color>
                </ResourceDictionary>
                """);
            const string declarations = """namespace Fixture; public static class Keys { public const string Accent = "Accent"; }""";
            File.WriteAllText(keys, declarations);
            var restore = await BuildTaskTestHost.Run(themeProject, "Restore");
            Assert.True(restore.ExitCode == 0, restore.Text);
            var neutral = await BuildAndReadCatalog("");
            var catalog = neutral.Catalog.Split(':');
            Assert.Equal(4, catalog.Length);
            Assert.Equal("palette.xaml", Encoding.UTF8.GetString(Convert.FromBase64String(catalog[1])));
            var dictionary = XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(catalog[3])));
            var keyedColor = Assert.Single(dictionary.Elements());
            Assert.Equal("Color", keyedColor.Name.LocalName);
            Assert.Equal("Accent", (string?)keyedColor.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")));
            Assert.Equal(32, Convert.FromBase64String(neutral.Constants).Length);

            File.WriteAllText(keys, """[assembly: System.Reflection.AssemblyCulture("fr-FR")]""" + Environment.NewLine + declarations);
            var nonNeutral = await BuildAndReadCatalog("fr-FR");
            Assert.Empty(nonNeutral.Catalog);
            Assert.Equal(32, Convert.FromBase64String(nonNeutral.Constants).Length);
            Assert.NotEqual(neutral.Constants, nonNeutral.Constants);

            async Task<(string Catalog, string Constants)> BuildAndReadCatalog(string culture)
            {
                var build = await BuildTaskTestHost.Run(themeProject, "Build");
                Assert.True(build.ExitCode == 0, build.Text);
                var identity = AssemblyName.GetAssemblyName(themeAssembly);
                Assert.Equal(culture, identity.CultureName);
                var project = Path.Combine(root, "ReadCatalog.proj");
                var task = Path.Combine(AppContext.BaseDirectory, "XamlToCSharpGenerator.Build.Tasks.dll");
                new XElement("Project",
                    new XElement("UsingTask", new XAttribute("TaskName", "WxsgCollectEditorResourceCatalog"), new XAttribute("AssemblyFile", task)),
                    new XElement("ItemGroup",
                        new XElement("Implementation", new XAttribute("Include", themeAssembly),
                            new XElement("ReferenceSourceTarget", "ProjectReference"),
                            new XElement("MSBuildSourceProjectFile", themeProject),
                            new XElement("FusionName", identity.FullName)),
                        new XElement("ThemeProject", new XAttribute("Include", themeProject))),
                    new XElement("Target", new XAttribute("Name", "ReadCatalog"),
                        new XElement("WxsgCollectEditorResourceCatalog", new XAttribute("ProjectReferences", "@(Implementation)"),
                            new XAttribute("ResolvedAssemblies", "@(Implementation)"), new XAttribute("CopyLocalFiles", "@(Implementation)"),
                            new XAttribute("DirectProjects", "@(ThemeProject)"),
                            new XElement("Output", new XAttribute("TaskParameter", "Catalog"), new XAttribute("PropertyName", "Catalog")),
                            new XElement("Output", new XAttribute("TaskParameter", "Constants"), new XAttribute("PropertyName", "Constants"))),
                        new XElement("Message", new XAttribute("Importance", "high"),
                            new XAttribute("Text", "Catalog=[$(Catalog)] Constants=[$(Constants)]")))).Save(project);
                var scan = await BuildTaskTestHost.Run(project, "ReadCatalog");
                Assert.True(scan.ExitCode == 0, scan.Text);
                var captured = Regex.Match(scan.Text, @"(?m)^\s*Catalog=\[([^]\r\n]*)\] Constants=\[([^]\r\n]*)\]");
                Assert.True(captured.Success, scan.Text);
                return (captured.Groups[1].Value, captured.Groups[2].Value);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
