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
        VerifyViewConfirmation(action);

        string Options(string group, string framework, string declared) =>
            CreateConfig(path, itemGroup: group, targetFramework: framework, targetFrameworks: declared)
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor37 = true");

        Task<XamlTypeViewAction?> Find(Solution state, string text) =>
            XamlTypeViewAction.FindAsync(state.Projects.ToArray(), new[] { owner }, path, text,
                selection, (_, _) => Task.CompletedTask, token);
    }

    private static void VerifyViewConfirmation(XamlTypeViewAction action)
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
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("View migration preview failed.", failure);
    }
}
