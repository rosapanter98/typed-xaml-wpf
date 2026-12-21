using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

// A real Toolkit generator supplies the setters the editor must discover across assemblies.
public sealed partial class ToolkitColumnRow : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string borrower = "";

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool returned;

    public string Status => Returned ? "Available" : "On loan";
    public int Quantity { get; set; }
    public bool? Verified { get; set; }
}

internal static partial class Program
{
    private static async Task VerifyCompactSyntaxAsync(Project properties, Project olderProperties, Project forms22, Project extensions, Project canonical,
        string path, string page, CancellationToken token)
    {
        const string original = """<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""";

        async Task Check(Project project, string body, string from, string? to)
        {
            var markup = page.Replace(original, body);
            var start = markup.LastIndexOf(from, StringComparison.Ordinal);
            var result = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { project },
                new[] { project.FilePath! }, path, markup, new TextSpan(start + 1, 0), token);
            if (to is null)
            {
                Require(result is null, "Unexpected shorthand edit for " + body);
                return;
            }
            Require(result is not null && result.Edits.Length == 1 && result.TryApply(markup, out var edited) &&
                edited == page.Replace(original, body.Replace(from, to)) && !result.TryApply(markup + " ", out _),
                "Expected only " + from + " → " + to + " for " + body);
        }

        const string bind = """<TextBlock Text="{tx:Bind Path=Owner.Name, Mode=OneWay}" />""";
        const string spacing = """<StackPanel tx:StackPanel.Spacing="8"><TextBlock Text="tx:Bind" /></StackPanel>""";
        const string label = """<ComboBox tx:ComboBox.Label="_Type" />""";
        const string sorted = """<DataGrid ItemsSource="{tx:Bind Rows}" tx:Items.SortBy="LabelCode desc"/>""";
        await Check(properties, sorted, "tx:Items.SortBy", "SortBy");
        await Check(forms22, sorted, "tx:Items.SortBy", null);
        await Check(properties, label, "tx:ComboBox.Label", "Label");
        await Check(forms22, label, "tx:ComboBox.Label", null);
        await Check(properties, spacing, "tx:StackPanel.Spacing", "Spacing");
        await Check(olderProperties, spacing, "tx:StackPanel.Spacing", "Spacing");
        await Check(olderProperties, """<ListBox SelectionMode="Multiple" tx:ListBox.SelectedItems="{tx:Bind Chosen}"/>""",
            "tx:ListBox.SelectedItems", null);
        await Check(olderProperties, """<DataGrid tx:DataGrid.SelectedItems="{tx:Bind Chosen}"/>""",
            "tx:DataGrid.SelectedItems", null);
        await Check(properties, """<ListBox SelectionMode="Multiple" tx:ListBox.SelectedItems="{tx:Bind Chosen}"/>""",
            "tx:ListBox.SelectedItems", "SelectedItems");
        await Check(properties, """<DataGrid tx:DataGrid.SelectedItems="{tx:Bind Chosen}"/>""",
            "tx:DataGrid.SelectedItems", "SelectedItems");
        await Check(properties, """<DataGrid tx:DataGrid.SelectedItems="{Binding Chosen}"/>""",
            "tx:DataGrid.SelectedItems", null);
        await Check(properties, """<Grid tx:Grid.Rows="Auto,*"><TextBlock Grid.Row="1" /></Grid>""", "Grid.Row=\"1\"", "Row=\"1\"");
        await Check(properties, """<Grid tx:Grid.Rows="Auto,*"><TextBlock Grid.Row="1" /></Grid>""", "tx:Grid.Rows", "Rows");
        await Check(extensions, bind, "tx:Bind", "Bind");
        await Check(extensions, """<Button Command="{tx:Call SaveAsync(), When='CanEdit'}" />""", "tx:Call", "Call");
        await Check(extensions, """<TextBlock xmlns:y="urn:typed-xaml" Visibility="{y:Visible CanEdit}" />""", "y:Visible", "Visible");
        await Check(properties, bind, "tx:Bind", null);
        await Check(extensions, spacing, "tx:StackPanel.Spacing", null);
        await Check(canonical, bind, "tx:Bind", null);
        await Check(extensions, """<TextBlock xmlns:tx="urn:vendor" Text="{tx:Bind Name}" />""", "tx:Bind", null);
        await Check(extensions, """<TextBlock Text="literal {tx:Bind Name}" />""", "tx:Bind", null);
        await Check(properties, """<StackPanel Spacing="2" tx:StackPanel.Spacing="8" />""", "tx:StackPanel.Spacing", null);

        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("Column Bind=\"", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("a:Column Header='Test' Bind='Draft.", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Bind=\"", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Column local:Bind=\"", true),
            "Only a column's Bind value should trigger row completion.");
    }
}
