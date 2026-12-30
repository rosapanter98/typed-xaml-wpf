using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class NativePageSelectionTests
{
    [Fact]
    public async Task Generic_child_alone_selects_for_build_and_design_time_until_the_directive_is_removed()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml generic selection ");
        try
        {
            const string page = """
                <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="clr-namespace:Example" x:Class="Example.Editor">
                    <local:Picker g:TypeArguments="local:Supplier"/>
                </UserControl>
                """;
            var path = Path.Combine(directory.FullName, "Editor.xaml");
            File.WriteAllText(path, page);
            var project = Path.Combine(directory.FullName, "Select.proj");
            var task = Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgSelectXaml"), new XAttribute("AssemblyFile", task)),
                new XElement("Target", new XAttribute("Name", "Select"),
                    new XElement("WxsgSelectXaml", new XAttribute("Pages", "Editor.xaml"),
                        new XAttribute("DefaultCompile", "auto"), new XAttribute("ProjectDirectory", directory.FullName),
                        new XAttribute("CollectDesignTimeInputs", true), new XAttribute("GlobalXmlnsPrefixes", "g=urn:typed-xaml"),
                        new XAttribute("ManifestFile", Path.Combine(directory.FullName, "obj", "selection.inputs")),
                        new XElement("Output", new XAttribute("TaskParameter", "SelectedPages"), new XAttribute("ItemName", "Selected")),
                        new XElement("Output", new XAttribute("TaskParameter", "NativePages"), new XAttribute("ItemName", "Native")),
                        new XElement("Output", new XAttribute("TaskParameter", "SelectionChanged"), new XAttribute("PropertyName", "Changed"))),
                    new XElement("Message", new XAttribute("Importance", "high"),
                        new XAttribute("Text", "Changed=$(Changed) Automatic=[@(Selected->'%(TypedXamlAutomaticSelection)')] Native=[@(Native)]")))).Save(project);

            await Check("Changed=True Automatic=[true] Native=[]");
            await Check("Changed=False Automatic=[true] Native=[]");
            File.WriteAllText(path, page.Replace(" g:TypeArguments=\"local:Supplier\"", ""));
            await Check("Changed=True Automatic=[] Native=[Editor.xaml]");

            async Task Check(string expected)
            {
                var result = await BuildTaskTestHost.Run(project, "Select");
                Assert.True(result.ExitCode == 0, result.Text);
                Assert.Contains(expected, result.Text, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
            var assembly = Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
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
            var assembly = Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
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

    [Fact]
    public async Task SelectsGrid34SyntaxAutomaticallyAndInvalidatesManifestWhenRemoved()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml grid34 selection ");
        try
        {
            const string ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            const string x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var layoutPath = Path.Combine(directory.FullName, "LayoutGrid.xaml");
            var validationPath = Path.Combine(directory.FullName, "ValidationGrid.xaml");
            var columnPath = Path.Combine(directory.FullName, "ColumnGrid.xaml");
            var explicitPath = Path.Combine(directory.FullName, "ExplicitGrid.xaml");
            var stockPath = Path.Combine(directory.FullName, "StockGrid.xaml");

            File.WriteAllText(layoutPath,
                $"<DataGrid xmlns='{ns}' xmlns:x='{x}' x:Class='App.LayoutGrid' RememberLayout='Checkout.Loans' />");
            File.WriteAllText(validationPath,
                $"<DataGrid xmlns='{ns}' xmlns:x='{x}' x:Class='App.ValidationGrid' ShowValidation='True' />");
            File.WriteAllText(columnPath,
                $"<UserControl xmlns='{ns}' xmlns:x='{x}' x:Class='App.ColumnGrid'><DataGrid><Column Bind='Name' Editable='True' Format='N2' Sort='Ascending' Searchable='True' /></DataGrid></UserControl>");
            File.WriteAllText(explicitPath,
                $"<UserControl xmlns='{ns}' xmlns:x='{x}' xmlns:tx='urn:typed-xaml' x:Class='App.ExplicitGrid'><DataGrid tx:DataGrid.RememberLayout='Checkout.Explicit' tx:DataGrid.ShowValidation='True'><tx:Column Bind='Name' /></DataGrid></UserControl>");
            File.WriteAllText(stockPath,
                $"<DataGrid xmlns='{ns}' xmlns:x='{x}' x:Class='App.StockGrid' />");

            var manifest = Path.Combine(directory.FullName, "obj", "selection.inputs");
            var project = Path.Combine(directory.FullName, "Select34.proj");
            var assembly = Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll");
            new XElement("Project",
                new XElement("UsingTask", new XAttribute("TaskName", "WxsgSelectXaml"), new XAttribute("AssemblyFile", assembly)),
                new XElement("ItemGroup",
                    new XElement("Page", new XAttribute("Include", "LayoutGrid.xaml;ValidationGrid.xaml;ColumnGrid.xaml;ExplicitGrid.xaml;StockGrid.xaml"))),
                new XElement("Target", new XAttribute("Name", "Select"),
                    new XElement("WxsgSelectXaml", new XAttribute("Pages", "@(Page)"),
                        new XAttribute("DefaultCompile", "auto"), new XAttribute("ProjectDirectory", directory.FullName),
                        new XAttribute("Compact", true), new XAttribute("ImplicitProperties", true),
                        new XAttribute("ImplicitExtensions", true), new XAttribute("ManifestFile", manifest),
                        new XElement("Output", new XAttribute("TaskParameter", "SelectedPages"), new XAttribute("ItemName", "Selected")),
                        new XElement("Output", new XAttribute("TaskParameter", "NativePages"), new XAttribute("ItemName", "Native")),
                        new XElement("Output", new XAttribute("TaskParameter", "SelectionChanged"), new XAttribute("PropertyName", "Changed"))),
                    new XElement("Message", new XAttribute("Importance", "high"),
                        new XAttribute("Text", "Changed=$(Changed) Selected=[@(Selected)] Native=[@(Native)]")))).Save(project);

            var first = await BuildTaskTestHost.Run(project, "Select");
            Assert.True(first.ExitCode == 0, first.Text);
            Assert.Contains("Changed=True Selected=[LayoutGrid.xaml;ValidationGrid.xaml;ColumnGrid.xaml;ExplicitGrid.xaml] Native=[StockGrid.xaml]",
                first.Text, StringComparison.OrdinalIgnoreCase);

            var repeat = await BuildTaskTestHost.Run(project, "Select");
            Assert.True(repeat.ExitCode == 0, repeat.Text);
            Assert.Contains("Changed=False Selected=[LayoutGrid.xaml;ValidationGrid.xaml;ColumnGrid.xaml;ExplicitGrid.xaml] Native=[StockGrid.xaml]",
                repeat.Text, StringComparison.OrdinalIgnoreCase);

            // Removing RememberLayout returns the grid to native WPF and invalidates the selection manifest.
            File.WriteAllText(layoutPath, $"<DataGrid xmlns='{ns}' xmlns:x='{x}' x:Class='App.LayoutGrid' />");
            var removed = await BuildTaskTestHost.Run(project, "Select");
            Assert.True(removed.ExitCode == 0, removed.Text);
            Assert.Contains("Changed=True Selected=[ValidationGrid.xaml;ColumnGrid.xaml;ExplicitGrid.xaml] Native=[LayoutGrid.xaml;StockGrid.xaml]",
                removed.Text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
