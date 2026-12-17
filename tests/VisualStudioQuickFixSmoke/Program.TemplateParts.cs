using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyTemplatePartsAsync(Project dictionary, string projectPath, string path, CancellationToken token)
    {
        const string declarations = """
            using System.Windows;
            using System.Windows.Controls;
            using System.Windows.Controls.Primitives;
            using TypedXaml.Wpf;
            namespace TypedXaml.Wpf
            {
                public class TemplatedControlAttribute : System.Attribute { }
                public class PartAttribute : System.Attribute { public bool Required { get; set; } }
            }
            namespace QuickFixFixture
            {
                [TemplatePart(Name = "PART_Stop", Type = typeof(ButtonBase))]
                [TemplatePart(Name = "PART_Step", Type = typeof(ButtonBase))]
                [TemplatePart(Name = "PART_Input", Type = typeof(TextBox))]
                public class BaseCard : Control { }

                [TemplatedControl]
                public partial class Card : BaseCard
                {
                    [Part(Required = true)] private Button Apply { get; }
                }
            }
            """;
        var project = dictionary.AddDocument("Card.cs", declarations).Project;
        var contexts = new[] { project };
        var owners = new[] { projectPath };
        const string template = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:QuickFixFixture">
              <ControlTemplate x:Key="CardTemplate" TargetType="{x:Type local:Card}">
                <StackPanel>
                  <Button x:Name="PART_Stop"/>
                  <Button x:Name='PART_Aplpy'/>
                </StackPanel>
              </ControlTemplate>
            </ResourceDictionary>
            """;
        var index = template.IndexOf("PART_Aplpy", StringComparison.Ordinal);
        var caret = new TextSpan(index + 6, 0);
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("Button x:Name='PART_", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Name='", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Tag='PART_", true),
            "Typing PART_ should activate only the name trigger.");
        var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path, template, index + 5, token);
        Require(list != null && list.Members.SequenceEqual(new[] { "PART_Apply", "PART_Step" }) &&
            list.Span == new TextSpan(index, "PART_Aplpy".Length),
            "Offer unused, assignable inherited and source parts with the full name as the replacement span.");
        var fixedText = template.Replace("PART_Aplpy", "PART_Apply");
        var fix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(contexts, owners, path, template, caret, token);
        Require(fix != null && fix.TryApply(template, out var edited) && edited == fixedText &&
            !fix.TryApply(template + " ", out _), "Correct only the selected part in the original snapshot.");
        var hover = await XamlPropertyQuickInfoProvider.FindAsync(contexts, owners, path, fixedText, index, token);
        Require(hover is { } info && info.Span == new TextSpan(index, "PART_Apply".Length) &&
            info.Content.Contains("Card.PART_Apply") && info.Content.Contains("Button") && info.Content.Contains("Required"),
            "Quick Info must identify the owner, name, part type and requirement.");

        foreach (var invalid in new[]
        {
            template.Replace("PART_Aplpy", "PART_Inpt"),
            template.Replace("PART_Aplpy", "PART_Stpo"),
            template.Replace("PART_Stop", "Existing").Replace("PART_Aplpy", "PART_Stap"),
            template.Replace("</StackPanel>", "<TextBlock Text='{Binding ElementName=PART_Aplpy}'/></StackPanel>"),
            template.Replace("</StackPanel>", "<TextBlock><TextBlock.Text><Binding><Binding.ElementName>PART_Aplpy</Binding.ElementName></Binding></TextBlock.Text></TextBlock></StackPanel>"),
            template.Replace("x:Name='PART_Aplpy'", "Tag='PART_Aplpy'"),
            template.Replace("local:Card", "local:Missing")
        })
        {
            var at = invalid.IndexOf("PART_", invalid.LastIndexOf("<Button", StringComparison.Ordinal), StringComparison.Ordinal);
            Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(project, path, invalid,
                new TextSpan(at + 5, 0), token) is null, "Unsafe template part repair: " + invalid);
        }

        var missing = template.Replace("<Button x:Name='PART_Aplpy'/>", "<!-- preserve -->");
        var header = new TextSpan(missing.IndexOf("ControlTemplate", StringComparison.Ordinal), 0);
        var add = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(contexts, owners, path, missing, header, token);
        const string child = "<Button x:Name=\"PART_Apply\" />";
        var applied = missing.Replace("<Button x:Name=\"PART_Stop\"/>", child +
            (missing.Contains("\r\n") ? "\r\n" : "\n") + "      <Button x:Name=\"PART_Stop\"/>");
        Require(add != null && add.Edits.Length == 1 && XamlMissingTemplatePart.Preview(add) == child &&
            add.TryApply(missing, out var inserted) && inserted == applied && !add.TryApply(missing + " ", out _),
            "Preview and apply the same insertion without touching existing children or comments.");
        var selected = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, applied, token)
            ?? throw new InvalidOperationException("No resource dictionary context.");
        var compiler = new XamlToCSharpGenerator.WPF.Native.WpfNativeBindingCompiler(false);
        Require(compiler.PrepareResourceDictionary(selected.Input with { Text = missing }, selected.Compilation,
                selected.Options, token).Diagnostics.Any(d => d.Id == "TX0238") &&
            compiler.PrepareResourceDictionary(selected.Input, selected.Compilation, selected.Options, token).Success,
            "Inserting the part must clear TX0238 and leave a valid template.");

        var prefixed = missing.Substring(0, missing.IndexOf("<StackPanel>", StringComparison.Ordinal)) +
            "<p:Grid xmlns:p='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns='urn:other' />" +
            missing.Substring(missing.IndexOf("</ControlTemplate>", StringComparison.Ordinal));
        prefixed = prefixed.Replace("xmlns:x=", "xmlns:lang=").Replace("x:Key", "lang:Key").Replace("x:Type", "lang:Type")
            .Replace("ControlTemplate", "tx:Template");
        var prefixedFix = await XamlBindingQuickFixProvider.FindProjectFixAsync(project, path, prefixed,
            new TextSpan(prefixed.IndexOf("tx:Template", StringComparison.Ordinal), 0), token);
        Require(prefixedFix != null && prefixedFix.TryApply(prefixed, out var expanded) &&
            expanded == prefixed.Replace(" />", "><p:Button lang:Name=\"PART_Apply\" /></p:Grid>"),
            "Expanding an empty panel must use the active aliases for the element and the name directive.");

        foreach (var unsafeTemplate in new[]
        {
            applied, template, missing.Replace("StackPanel", "Border"),
            missing.Replace("</StackPanel>", "</StackPanel><Grid/>"),
            missing.Replace("local:Card", "local:Unknown"),
            missing.Replace("<StackPanel>", "<StackPanel><StackPanel.Children>").Replace("</StackPanel>", "</StackPanel.Children></StackPanel>")
        })
            Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(project, path, unsafeTemplate, header, token) is null,
                "Unsafe or unnecessary insertion: " + unsafeTemplate);

        var twoRequired = dictionary.AddDocument("Card.cs", declarations.Replace("private Button Apply",
            "private Button Reset { get; } [Part(Required = true)] private Button Apply")).Project;
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(twoRequired, path, missing, header, token) is null,
            "Do not select an arbitrary missing required part.");

        var nested = template.Replace("<Button x:Name='PART_Aplpy'/>",
            "<StackPanel.Resources><DataTemplate x:Key='Inner'><Button x:Name='PART_Aplpy'/></DataTemplate></StackPanel.Resources>");
        Require(await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path, nested,
            nested.IndexOf("PART_Aplpy", StringComparison.Ordinal) + 5, token) is null,
            "A nested template must not inherit the outer part list.");
        var compact = template.Replace("ControlTemplate", "tx:Template").Replace("{x:Type local:Card}", "local:Card")
            .Replace("PART_Aplpy", "");
        var emptyName = compact.IndexOf("''", StringComparison.Ordinal) + 1;
        var explicitList = await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path, compact, emptyName, token);
        Require(explicitList?.Members.SequenceEqual(new[] { "PART_Apply", "PART_Step" }) == true,
            "Explicit List Members should also work in an empty tx:Template child name.");
    }
}
