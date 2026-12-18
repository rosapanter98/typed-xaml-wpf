#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Build.Tests;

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
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:local="clr-namespace:Fixture">
                  <Color x:Key="Accent">Coral</Color>
                  <Style x:Key="ButtonStyle" TargetType="Button">
                    <Style.Resources>
                      <Style x:Key="NestedStyle" TargetType="Border" />
                    </Style.Resources>
                  </Style>
                  <Style x:Key="DefaultStyle">
                    <Style.Resources>
                      <Style x:Key="NestedStyle" TargetType="Border" />
                    </Style.Resources>
                  </Style>
                  <Style x:Key="RuntimeStyle" TargetType="{x:Static local:Keys.StyleType}" />
                  <Style x:Key="CustomStyle" TargetType="{x:Type local:CustomButton}" />
                  <Style x:Key="PropertyElementStyle">
                    <Style.TargetType><x:Type TypeName="Button" /></Style.TargetType>
                  </Style>
                  <ControlTemplate x:Key="BaseTemplate" TargetType="{x:Type Control}"><Border /></ControlTemplate>
                </ResourceDictionary>
                """);
            const string declarations = """
                namespace Fixture;
                public class CustomButton : System.Windows.Controls.Button { }
                public static class Keys
                {
                    public const string Accent = "Accent";
                    public static System.Type StyleType => typeof(System.Windows.Controls.Button);
                }
                """;
            File.WriteAllText(keys, declarations);
            var restore = await BuildTaskTestHost.Run(themeProject, "Restore");
            Assert.True(restore.ExitCode == 0, restore.Text);
            var neutral = await BuildAndReadCatalog("");
            var catalog = neutral.Catalog.Split(':');
            Assert.Equal(4, catalog.Length);
            Assert.Equal("palette.xaml", Encoding.UTF8.GetString(Convert.FromBase64String(catalog[1])));
            var dictionary = XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(catalog[3])));
            var keyAttribute = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
            var targetAttribute = XName.Get("TargetTypeId", "urn:typed-xaml:opaque-baml-resource");
            var entries = dictionary.Elements().ToDictionary(element => (string)element.Attribute(keyAttribute)!, StringComparer.Ordinal);
            Assert.Equal("Color", entries["Accent"].Name.LocalName);
            Assert.Equal("-55", (string?)entries["ButtonStyle"].Attribute(targetAttribute));
            Assert.Equal("-107", (string?)entries["BaseTemplate"].Attribute(targetAttribute));
            Assert.Null(entries["DefaultStyle"].Attribute(targetAttribute));
            Assert.Null(entries["RuntimeStyle"].Attribute(targetAttribute));
            Assert.Null(entries["CustomStyle"].Attribute(targetAttribute));
            Assert.Null(entries["PropertyElementStyle"].Attribute(targetAttribute));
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
                var task = Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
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
