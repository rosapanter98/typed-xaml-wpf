using System;
using System.IO;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    // The F12 command's initial filter only reads characters from an immutable editor snapshot.
    private sealed class EditorText311(string text) : RealProxy(typeof(ITextSnapshot))
    {
        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            object result = call.MethodName switch
            {
                "get_Length" => text.Length,
                "get_Item" => text[(int)call.Args[0]],
                "GetText" when call.ArgCount == 2 => text.Substring((int)call.Args[0], (int)call.Args[1]),
                _ => throw new NotSupportedException(call.MethodName)
            };
            return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
        }
    }

    private static async Task VerifyLanguage311Async()
    {
        static bool CanNavigate(string tag)
        {
            var snapshot = (ITextSnapshot)new EditorText311(tag).GetTransparentProxy();
            return XamlNavigationAction.MayContainBinding(
                new SnapshotSpan(snapshot, tag.IndexOf("CompanyName", StringComparison.Ordinal) + 1, 0));
        }
        Require(CanNavigate("""<ui:AutoCompleteBox DisplayMemberPath="Company.CompanyName" SuggestAsync="{tx:Handler FindBorrowersAsync}"/>""") &&
            CanNavigate("""<ui:MultiSelectComboBox DisplayMemberPath = "Company.CompanyName" ItemsSource="{Bind Borrowers}"/>""") &&
            CanNavigate("""<Column SelectedValuePath="CompanyName" Lookup="{Bind Companies}" Bind="Name"/>""") &&
            !CanNavigate("""<TextBlock Text="CompanyName"/>""") &&
            !CanNavigate("""<local:Editor SelectedValuePathHint="CompanyName"/>""") &&
            !CanNavigate("""<local:Editor DisplayMemberPathHint="CompanyName"/>"""),
            "F12 must recognize suggestion and lookup paths before their providers while ignoring unrelated attributes.");

        using var workspace = new AdhocWorkspace();
        var path = Path.Combine(AppContext.BaseDirectory, "Language311.xaml");
        var owner = Path.Combine(AppContext.BaseDirectory, "Language311.csproj");
        var owners = new[] { owner };
        var token = CancellationToken.None;
        const string source = """
            namespace QuickFixFixture
            {
                public partial class View : System.Windows.Controls.UserControl
                {
                    public View(ViewModel model) { DataContext = model; }
                }
                public sealed class ViewModel : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Title => "Title";
                    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
                }
                public sealed class CaptionBox : System.Windows.Controls.TextBox { public string Caption => Text; }
            }
            """;
        var page = EditorXaml.Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"",
                "xmlns:tx=\"urn:typed-xaml\" tx:Scope.DataType=\"Auto\"")
            .Replace("<TextBlock Text=\"{Binding Name}\" />", """
                <StackPanel>
                  <local:CaptionBox x:Name="Editor" Text="{tx:Bind Title, Mode=OneWay}"/>
                  <TextBlock Text="{Bind #Editor.Caption}"/>
                </StackPanel>
                """);
        var config = CreateConfig(path, itemGroup: "WxsgNativePage", implicitExtensions: true);
        var fixture = AddProject(workspace.CurrentSolution, owner, path, page, config);
        var previous = fixture.Solution.WithDocumentText(fixture.SourceId, SourceText.From(source));
        var current = previous.WithAnalyzerConfigDocumentText(fixture.ConfigId, SourceText.From(
            config.Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor311 = true")));
        var projects = new[] { current.GetProject(fixture.ProjectId)! };
        var before = new[] { previous.GetProject(fixture.ProjectId)! };
        var name = page.IndexOf("#Editor", StringComparison.Ordinal);
        var member = name + "#Editor.".Length;
        var model = page.IndexOf("Title", StringComparison.Ordinal);
        Require(XamlBindingMemberCompletionProvider.CanTrigger("Bind #", true) &&
            XamlBindingMemberCompletionProvider.CanTrigger("tx:Bind Path=#", true) &&
            !XamlBindingMemberCompletionProvider.CanTrigger("Binding #", true) &&
            !XamlBindingMemberCompletionProvider.CanTrigger("Bind Title, FallbackValue=#", true),
            "Only typed element paths should trigger name completion.");
        var names = await XamlBindingMemberCompletionProvider.FindMembersAsync(projects, owners, path, page, name + 1, token);
        var properties = await XamlBindingMemberCompletionProvider.FindMembersAsync(projects, owners, path, page, member, token);
        Require(names?.Members.Single() == "Editor" && properties?.Members.Contains("Caption") == true,
            "A named path should complete the page element and its own properties.");
        var declaration = await Definition(projects, name + 1);
        Require(declaration?.Path == path && declaration.Span.Start == page.IndexOf("Editor", StringComparison.Ordinal) &&
            declaration.Text.ToString(declaration.Span) == "Editor", "F12 should go to the named XAML object.");
        var property = await Definition(projects, member);
        var title = await Definition(projects, model);
        Require(property?.Text.ToString(property.Span) == "Caption" && title?.Text.ToString(title.Span) == "Title",
            "F12 should resolve the named element and inferred model independently.");
        Require(await Definition(before, name + 1) is null && await Definition(before, model) is null,
            "Older packages must not offer navigation for Auto or #Name.");

        Task<XamlBindingNavigation.Target?> Definition(Project[] contexts, int offset) =>
            XamlBindingNavigation.FindDefinitionAsync(contexts, owners, path, page, new TextSpan(offset, 0), token);
    }
}
