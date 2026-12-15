using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Shared;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static void VerifyProjectOptOut(Project compact, Project properties, Project extensions, Project canonical, string path)
    {
        foreach (var example in new[] { "<User|Control", " <a:Win|dow Width='10'>", "<Grid Ro|ws='Auto,*'/>",
            "Text='{Bi|nd Name}'", "Text='{a:Ca|ll Save()}'", "  tx:StackPanel.Spac|ing = '8'", " DataTy|pe='ViewModel'" })
            Require(XamlProjectAction.IsCandidate(example.Replace("|", ""), example.IndexOf('|')),
                "Missing project option at " + example);
        foreach (var example in new[] { "<TextB|lock", "Content='Spac|ing'", "Text='{Bind Ow|ner}'", "Text='{Bindi|ng Name}'" })
            Require(!XamlProjectAction.IsCandidate(example.Replace("|", ""), example.IndexOf('|')),
                "Unexpected project option at " + example);

        string[] owner = [compact.FilePath!];
        var choices = XamlProjectAction.Choices([compact], owner, path);
        Require(choices.Length == 3 && choices.Distinct().Count() == 3, "Every enabled compact option should be offered once.");
        Require(XamlProjectAction.Choices([properties], owner, path).SequenceEqual(new[] { CompactOptOut.Properties }) &&
            XamlProjectAction.Choices([extensions], owner, path).SequenceEqual(new[] { CompactOptOut.Extensions }) &&
            XamlProjectAction.Choices([canonical], owner, path).IsEmpty, "Only enabled shorthand settings may be disabled.");
        Require(XamlProjectAction.Choices([compact], [owner[0], owner[0] + ".linked.csproj"], path).IsEmpty &&
            XamlProjectAction.Choices([compact, properties], owner, path).IsEmpty &&
            XamlProjectAction.Choices([compact], owner, path + ".other.xaml").IsEmpty,
            "Avoid linked, ambiguous or missing WPF owners.");

        const string reference = "<ItemGroup><ProjectReference Include='Model.csproj'><Private>true</Private></ProjectReference></ItemGroup>";
        const string project = "<Project Sdk='Microsoft.NET.Sdk'>\r\n  <!-- keep -->\r\n  " + reference + "\r\n</Project >";
        foreach (var option in choices)
        {
            var property = CompactProjectEdit.PropertyName(option);
            var expected = $"<{property}>false</{property}>";
            var add = XamlProjectAction.Change.Plan(project, option);
            Require(add is not null && add.Preview.Contains(expected) && add.After.Contains(expected) &&
                add.After.Contains("<!-- keep -->") && add.After.Contains(reference) && add.Span.Length == 0 &&
                project.Insert(add.Span.Start, add.Replacement) == add.After,
                "Preview an insertion and edit only that range for " + property);
            var existing = $"<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><{property}>true</{property}></PropertyGroup></Project>";
            var replace = XamlProjectAction.Change.Plan(existing, option);
            Require(replace is not null && replace.After == existing.Replace("true", "false") &&
                existing.Remove(replace.Span.Start, replace.Span.Length).Insert(replace.Span.Start, replace.Replacement) == replace.After &&
                replace.After.Remove(replace.Span.Start, replace.Replacement.Length)
                    .Insert(replace.Span.Start, existing.Substring(replace.Span.Start, replace.Span.Length)) == existing,
                "A single reversible edit must preserve the rest of the project for " + property);
            Require(XamlProjectAction.Change.Plan(existing.Replace("true", "false"), option) is null &&
                XamlProjectAction.Change.Plan(existing.Replace("<PropertyGroup>", "<PropertyGroup Condition='false'>"), option) is null &&
                XamlProjectAction.Change.Plan(existing.Replace("true", "$(Override)"), option) is null,
                "Never rewrite an opt-out, a conditional group or a property expression for " + property);
        }
    }
}
