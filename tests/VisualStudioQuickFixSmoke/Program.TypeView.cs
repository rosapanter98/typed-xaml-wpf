using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyTypeViewAsync()
    {
        using var workspace = new AdhocWorkspace();
        var path = Path.Combine(AppContext.BaseDirectory, "Orders.xaml");
        var owner = Path.Combine(AppContext.BaseDirectory, "QuickFixFixture.csproj");
        var token = CancellationToken.None;
        var marker = "<TextBlock Text=\"{Binding Name}\" />";
        var editor = EditorXaml.Replace(marker, """
            <StackPanel>
                    <TextBlock Text="{Binding Name}" />
                    <TextBox x:Name="Editor" Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
                    <Button Content="Save" IsEnabled="{Binding CanEdit}" />
                    <TextBlock Text="{Binding Text, ElementName=Editor}" />
                </StackPanel>
            """);
        var stored = EditorXaml.Replace("{Binding Name}", "{Binding DiskOnly}");
        var selection = new TextSpan(editor.IndexOf("x:Class", StringComparison.Ordinal), 0);
        const string frameworks = "net48,net481";
        var first = AddProject(workspace.CurrentSolution, owner, path, stored,
            Options("WxsgNativePage", "net48", frameworks));
        var second = AddProject(first.Solution, owner, path, stored,
            Options("TypedXamlMigrationPage", "net481", frameworks));
        var solution = second.Solution;
        var action = await Find(solution, editor);
        Require(action is { HasPreview: true, DisplayText: "Type this view…" } &&
            (string?)await action.GetPreviewAsync(token) == action.Preview &&
            action.Preview.Contains("QuickFixFixture.ViewModel") && action.Preview.Contains("3 bindings to convert") &&
            action.Preview.Contains("1 to keep in WPF") && action.Preview.Contains("ElementName") &&
            action.Preview.Contains("{Binding Name}") && action.Preview.Contains("{tx:Bind Name, Mode=OneWay}") &&
            !action.Preview.Contains("DiskOnly"), "Expected the open view's type, actual edits and skipped bindings.");
        Require(action!.Fix.TryApply(editor, out var applied) &&
            applied.Contains("tx:Scope.DataType=\"local:ViewModel\"") &&
            applied.Contains("{tx:Bind Name, UpdateSourceTrigger=PropertyChanged}") &&
            applied.Contains("{Binding Text, ElementName=Editor}") &&
            !action.Fix.TryApply(editor + " ", out _), "Typing the view changed an unrelated binding or an edited buffer.");
        Require(await Find(solution, applied) is null, "The same view was proposed twice.");
        var typo = editor.Replace("</StackPanel>", "<TextBlock Text=\"{Binding Missing}\" /></StackPanel>");
        var review = await Find(solution, typo);
        Require(review != null && review.Preview.Contains("2 to keep in WPF (1 possible error)") &&
            review.Preview.Contains("Check path — Missing") && review.Fix.TryApply(typo, out var safe) &&
            safe.Contains("{Binding Missing}"), "A suspect binding should be highlighted and left untouched.");
        Require(await Find(first.Solution, editor) is null, "A missing target framework did not block a view-wide edit.");
        var older = solution.WithAnalyzerConfigDocumentText(second.ConfigId,
            SourceText.From(CreateConfig(path, targetFramework: "net481", targetFrameworks: frameworks)));
        Require(await Find(older, editor) is null, "An older compiler received a 3.7 view conversion.");
        var disabled = solution.WithAnalyzerConfigDocumentText(second.ConfigId,
            SourceText.From(Options("VendorOwned", "net481", frameworks)));
        Require(await Find(disabled, editor) is null, "A file opted out of Native received a view conversion.");
        var conflict = solution.WithDocumentText(second.SourceId, SourceText.From("#define ALTERNATE_FRAMEWORK\n" + ModelSource));
        Require(await Find(conflict, editor) is null, "Frameworks with different Name properties agreed on a conversion.");
        var newer = await Find(solution, editor.Replace("ElementName=Editor", "ElementName=Other"));
        Require(newer is not null && !newer.AgreesWith(action), "A changed, untouched binding retained the previous confirmation.");
        Require(XamlTypeViewAction.IsCandidate("<UserControl") && XamlTypeViewAction.IsCandidate(" x:Class=\"View\"") &&
            !XamlTypeViewAction.IsCandidate(marker), "The batch action must stay off ordinary binding edits.");
        var plain = editor.Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"", "");
        Require(await Find(solution, plain) is null, "The new picker was offered with a 3.7 compiler.");
        string Current(string group, string framework, string declared = frameworks) => Options(group, framework, declared)
            .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor38 = true");
        var partial = solution.WithAnalyzerConfigDocumentText(first.ConfigId,
            SourceText.From(Current("WxsgNativePage", "net48")));
        Require(await Find(partial, plain) is null, "Every consuming project must support the new workflow.");
        var modern = partial.WithAnalyzerConfigDocumentText(second.ConfigId,
            SourceText.From(Current("TypedXamlMigrationPage", "net481")));
        var picker = await Find(modern, plain);
        Require(picker is { NeedsChoice: true } && picker.Preview.Contains("Choose the runtime DataContext"),
            "A view without a model should ask for a type.");
        const string model = "QuickFixFixture.ViewModel";
        var choices = picker!.ModelChoices(token);
        Require(choices.Contains(model) && !choices.Contains("QuickFixFixture.View"),
            "The picker must offer accessible models that can notify bindings.");
        var chosen = await Find(modern, plain, model);
        Require(chosen is { NeedsChoice: false, SelectedModel: model } && chosen.Preview.Contains("Selected explicitly") &&
            chosen.Fix.TryApply(plain, out var chosenText) && chosenText.Contains("tx:Scope.DataType=\"local:ViewModel\""),
            "An explicit selection needs a fresh preview using the selected type.");
        var disagreement = modern.WithDocumentText(second.SourceId, SourceText.From("#define ALTERNATE_FRAMEWORK\n" + ModelSource));
        Require(await Find(disagreement, plain, model) is null && await Find(modern, plain, "Other.Type") is null,
            "An unknown type or incompatible target must block the chosen conversion.");
        var constructor = ModelSource.Replace("View : UserControl { }",
            "View : UserControl { public View(ViewModel model) { DataContext = model ?? throw new System.ArgumentNullException(); } }");
        var oneTarget = modern.WithDocumentText(first.SourceId, SourceText.From(constructor));
        Require(await Find(oneTarget, plain) is null, "A type inferred on only one target was accepted.");
        var both = oneTarget.WithDocumentText(second.SourceId, SourceText.From(constructor));
        var inferred = await Find(both, plain);
        Require(inferred is { NeedsChoice: false } && inferred.Preview.Contains("ViewModel.cs:") &&
            inferred.Preview.Contains("DataContext = model") && inferred.Preview.Contains(model) &&
            inferred.Fix.TryApply(plain, out var inferredText) && inferredText.Contains("{tx:Bind Name, Mode=OneWay}") &&
            !inferred.AgreesWith(chosen!), "The constructor suggestion should display its source and require its own confirmation.");
        var moved = both.WithDocumentText(first.SourceId, SourceText.From("\n" + constructor))
            .WithDocumentText(second.SourceId, SourceText.From("\n" + constructor));
        Require(await Find(moved, plain) is { } updated && !updated.AgreesWith(inferred!),
            "Moving the source line must invalidate the old evidence.");
        var other = Path.Combine(AppContext.BaseDirectory, "Shared.csproj");
        var linked = AddProject(modern, other, path, stored, Current("WxsgNativePage", "net48", "net48"));
        Task<XamlTypeViewAction?> FindLinked(Solution state, string? selectedModel) =>
            XamlTypeViewAction.FindAsync(state.Projects.ToArray(), new[] { owner, other }, path, plain,
                selection, (_, _) => Task.CompletedTask, token, selectedModel);
        Require(await FindLinked(linked.Solution, model) is { } linkedAction && linkedAction.AgreesWith(chosen!),
            "Linked owners with the same runtime contract should agree on an explicit model.");
        var otherAssembly = linked.Solution.WithProjectAssemblyName(linked.ProjectId, "OtherAssembly");
        Require(await FindLinked(otherAssembly, null) is { NeedsChoice: true } linkedPicker &&
            !linkedPicker.ModelChoices(token).Contains(model) && await FindLinked(otherAssembly, model) is null,
            "Matching type names from different assemblies cannot establish a shared contract.");
        VerifyViewConfirmation(action, inferred!, picker, choices);

        string Options(string group, string framework, string declared) =>
            CreateConfig(path, itemGroup: group, targetFramework: framework, targetFrameworks: declared)
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor37 = true");

        Task<XamlTypeViewAction?> Find(Solution state, string text, string? selectedModel = null) =>
            XamlTypeViewAction.FindAsync(state.Projects.ToArray(), new[] { owner }, path, text,
                selection, (_, _) => Task.CompletedTask, token, selectedModel);
    }

    private static void VerifyViewConfirmation(XamlTypeViewAction action, XamlTypeViewAction inferred,
        XamlTypeViewAction picker, string[] choices)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                int accepted = 0;
                var content = action.CreateContent(() => accepted++);
                var bounds = new Rect(0, 0, 744, 490);
                content.Measure(bounds.Size);
                content.Arrange(bounds);
                content.UpdateLayout();
                var confirm = content.Children.OfType<CheckBox>().Single();
                var buttons = content.Children.OfType<DockPanel>().Single();
                var apply = buttons.Children.OfType<Button>().Single(button => button.IsDefault);
                var preview = content.Children.OfType<TextBox>().Single();
                Require(AutomationProperties.GetName(confirm).Contains("QuickFixFixture.ViewModel") &&
                    AutomationProperties.GetName(preview).Length != 0 && preview.IsReadOnly &&
                    preview.Text.Contains("tx:Scope.DataType") && preview.Text.Contains("ElementName") &&
                    preview.ActualHeight > 120 && !apply.IsEnabled, "The preview must identify the proposed runtime type.");
                confirm.IsChecked = true;
                Require(apply.IsEnabled, "Explicit acceptance did not enable Apply.");
                confirm.IsChecked = false;
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!apply.IsEnabled && accepted == 0, "A revoked confirmation was applied.");
                confirm.IsChecked = true;
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(accepted == 1, "Apply did not return the confirmed plan.");
                var inferredContent = inferred.CreateContent(() => { });
                Require(inferredContent.Children.OfType<TextBlock>().Any(item => item.Text.Contains("ViewModel.cs:")) &&
                    inferredContent.Children.OfType<CheckBox>().Single().IsChecked == false,
                    "A suggestion from code-behind needs visible evidence and an unchecked confirmation.");
                string? selected = null;
                var chooser = picker.CreatePickerContent(choices, null, name => selected = name);
                var search = chooser.Children.OfType<TextBox>().Single();
                var list = chooser.Children.OfType<ListBox>().Single();
                var review = chooser.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
                Require(!review.IsEnabled && list.SelectedIndex == -1 && AutomationProperties.GetName(search).Length > 0 &&
                    AutomationProperties.GetName(list).Length > 0, "The picker cannot silently select a model.");
                search.Text = "viewmodel";
                Require(list.Items.Count == 1 && !review.IsEnabled, "Filtering must not count as choosing.");
                list.SelectedIndex = 0;
                Require(review.IsEnabled, "An explicit model selection did not enable the preview.");
                review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(selected == "QuickFixFixture.ViewModel", "The chooser selected the wrong type.");
                search.Text = "Other.Company.Model";
                Require(list.SelectedIndex == -1 && review.IsEnabled, "A fully qualified name should be reviewable.");
                review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(selected == "Other.Company.Model", "Changing the type preserved a stale selection.");
                var retry = picker.CreatePickerContent(choices, selected, name => selected = name);
                var retryButton = retry.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
                Require(!retryButton.IsEnabled && retry.Children.OfType<TextBox>().Single().Text == selected,
                    "A rejected selection should be editable without immediately resubmitting it.");
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("View migration preview failed.", failure);
    }
}
