using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Language.Intellisense;
using TypedXaml.Wpf.VisualStudio;

using TypedXaml.Wpf.Core.Binding;

internal static partial class Program
{
    private const string EditorXaml = """
        <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                     xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                     xmlns:local="clr-namespace:QuickFixFixture"
                     mc:Ignorable="d" x:Class="QuickFixFixture.View"
                     d:DataContext="{d:DesignInstance Type=local:ViewModel}">
            <TextBlock Text="{Binding Name}" />
        </UserControl>
        """;

    // Opt-in timings separate symbol resolution from VS scheduling and tooltip display.
    private static async Task MeasureLookupsAsync(Project project, string owner, string path, string view, CancellationToken token)
    {
        const string binding = "<TextBlock Text=\"{tx:Bind Owner.Name}\" />";
        var markup = view.Replace(binding, "<StackPanel>" + string.Concat(Enumerable.Repeat(binding, 100)) + "</StackPanel>");
        var first = markup.IndexOf("Owner.Name", StringComparison.Ordinal);
        var last = markup.LastIndexOf("Owner.Name", StringComparison.Ordinal) + "Owner.".Length;
        Require(first >= 0 && last - first > 1000, "The editor benchmark needs a populated page.");
        var contexts = new[] { project };
        var owners = new[] { owner };
        var clock = new System.Diagnostics.Stopwatch();
        for (var index = 0; index < 24; index++)
        {
            var position = index % 2 == 0 ? first : last;
            var name = index % 2 == 0 ? "Owner" : "Name";
            clock.Restart();
            var hover = await XamlPropertyQuickInfoProvider.FindAsync(contexts, owners, path, markup, position, token)
                .ConfigureAwait(false);
            var hoverTicks = clock.ElapsedTicks;
            Require(hover?.Span == new TextSpan(position, name.Length), "Unexpected hover range.");
            clock.Restart();
            var definition = await XamlBindingNavigation.FindDefinitionAsync(contexts, owners, path, markup,
                new TextSpan(position, 0), token).ConfigureAwait(false);
            var definitionTicks = clock.ElapsedTicks;
            Require(definition?.Text.ToString(definition.Span) == name, "Unexpected definition.");
            if (index >= 4)
                Console.WriteLine($"Lookup {index} {hoverTicks} {definitionTicks} {System.Diagnostics.Stopwatch.Frequency}");
        }

        // A full Find References scan cannot use a cached hover or definition result.
        // Time the binding walk separately from acquiring the Roslyn project snapshot.
        var snapshot = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, markup, token)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("Missing reference benchmark input.");
        for (var index = 0; index < 24; index++)
        {
            clock.Restart();
            var references = WpfBindingReferenceService.FindPropertyReferences(snapshot.Input, snapshot.Compilation,
                snapshot.Options, token);
            var elapsed = clock.ElapsedTicks;
            Require(references.Length == 200 && references[0].Span == new TextSpan(first, 5) &&
                references[199].Span == new TextSpan(last, 4), "Expected every Owner and Name reference.");
            if (index >= 4)
                Console.WriteLine($"References {index} {elapsed} {System.Diagnostics.Stopwatch.Frequency}");
        }

        // Replay one completion session over unsaved snapshots. Include project configuration
        // and provider work, exclude fixture creation, VS scheduling and popup rendering.
        var prefixes = new[] { "", "D", "Di", "Dis", "Disp", "Displ" };
        var edits = prefixes.Select(prefix => markup.Remove(last, 4).Insert(last, prefix)).ToArray();
        AppDomain.MonitoringIsEnabled = true;
        var domain = AppDomain.CurrentDomain;
        for (var session = 0; session < 6; session++)
        {
            // A changed sibling prevents a cache hit when opening the next session.
            var pages = edits.Select(page => page.Replace("<StackPanel>", $"<StackPanel Tag=\"{session}\">")).ToArray();
            var position = pages[0].LastIndexOf("Owner.", StringComparison.Ordinal) + "Owner.".Length;
            for (var index = 0; index < prefixes.Length; index++)
            {
                var allocated = domain.MonitoringTotalAllocatedMemorySize;
                clock.Restart();
                var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path,
                    pages[index], position + prefixes[index].Length, token).ConfigureAwait(false);
                var elapsed = clock.ElapsedTicks;
                allocated = domain.MonitoringTotalAllocatedMemorySize - allocated;
                Require(list?.Span == new TextSpan(position, prefixes[index].Length) &&
                    list.Members.Contains("DisplayTitle"), "Unexpected completion after Owner." + prefixes[index]);
                if (session > 0)
                    Console.WriteLine($"Completion {session} {index} {elapsed} {System.Diagnostics.Stopwatch.Frequency} {allocated}");
            }
        }
    }

    private const string ModelSource = """
        using System.ComponentModel;
        using System.Windows.Controls;

        namespace QuickFixFixture
        {
            public partial class View : UserControl { }
            public sealed class CustomEditor : TextBox
            {
                public static readonly System.Windows.DependencyProperty SearchProperty =
                    System.Windows.DependencyProperty.Register(nameof(Search), typeof(string), typeof(CustomEditor));
                public string Search
                {
                    get => (string)GetValue(SearchProperty);
                    set => SetValue(SearchProperty, value);
                }
            }

            public class BaseModel { public string State { get; set; } }
            public sealed class DerivedModel : BaseModel { public string Stale { get; set; } }

            public sealed class CheckoutRow : INotifyPropertyChanged
            {
                public bool CanReturn => true;
                public string LabelCode { get; set; }
                public string LabelText { get; set; }
                public event PropertyChangedEventHandler PropertyChanged;
            }

            public enum RecordStatus { Active, Draft, Retired }

            public sealed class ViewModel : INotifyPropertyChanged
            {
                public RecordStatus Status { get; set; }
        #if ALTERNATE_FRAMEWORK
                public int Name { get; set; } = 3;
        #else
                /// <summary>Equipment display name.</summary>
                public string Name { get; set; } = "Quick fix";
        #endif
                public System.Collections.ObjectModel.ObservableCollection<CheckoutRow> Chosen { get; } = new System.Collections.ObjectModel.ObservableCollection<CheckoutRow>();
                public CheckoutRow[] Rows { get; } = new CheckoutRow[0];
                public bool CanEdit => true;
                public System.Threading.Tasks.Task SaveAsync() => System.Threading.Tasks.Task.CompletedTask;
                public void Return(CheckoutRow row) { }
                public void Edit(string title) { }
                public int InvalidResult() => 5;
                public void Track(Button sender, System.Windows.RoutedEventArgs args) { }
                public string LabelParent { get; set; }
                public string ChoiceA { get; set; }
                public string ChoiceB { get; set; }
                public string DisplayText { get; set; }
                public string DisplayTitle => "";
                public ViewModel Owner => this;
                public string StockReference => throw new System.InvalidOperationException();
                public event PropertyChangedEventHandler PropertyChanged
                {
                    add { }
                    remove { }
                }
            }
        }
        """;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            var analyzerType = Assembly.LoadFrom(args.Single())
                .GetType("TypedXaml.Wpf.Generator.WpfNativeDesignTimeAnalyzer", throwOnError: true)!;
            var analyzer = (DiagnosticAnalyzer)Activator.CreateInstance(analyzerType)!;
            var reference = new AnalyzerImageReference(ImmutableArray.Create(analyzer));
            await VerifyNotificationsAsync(reference).ConfigureAwait(false);
            await VerifyControlDebugAsync().ConfigureAwait(false);
            await VerifyLanguage311Async().ConfigureAwait(false);
            await VerifyGenericTypesAsync(reference).ConfigureAwait(false);
            await VerifyLiveDataAsync().ConfigureAwait(false);
            VerifyCompletionCommitOwnership();
            VerifyProjectChangeFilter();
            await VerifyBindingHoverAsync(Path.GetDirectoryName(args.Single())!).ConfigureAwait(false);
            await VerifyEditor36Async().ConfigureAwait(false);
            await VerifyEditor39Async(reference).ConfigureAwait(false);
            VerifyProfileNavigation();
            await VerifyProjectFixAsync(reference).ConfigureAwait(false);
            await VerifyTypeViewAsync().ConfigureAwait(false);
            await VerifyEnumCasesAsync(reference).ConfigureAwait(false);
            Console.WriteLine("Visual Studio quick-fix smoke passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void VerifyProjectChangeFilter()
    {
        var filter = new XamlProjectFilter();
        var owner = ProjectId.CreateNewId();
        var dependency = ProjectId.CreateNewId();
        var other = ProjectId.CreateNewId();
        var original = filter.Current;
        original.Projects = ImmutableHashSet.Create(owner);
        Require(!filter.ShouldRefresh(WorkspaceChangeKind.AdditionalDocumentChanged, owner, editWillCapture: true) &&
            filter.ShouldRefresh(WorkspaceChangeKind.AdditionalDocumentChanged, owner) &&
            filter.ShouldRefresh(WorkspaceChangeKind.DocumentChanged, owner, editWillCapture: true),
            "Only an additional-file notification before the pending edit captures its solution can share the refresh.");
        Require(!filter.ShouldRefresh(WorkspaceChangeKind.DocumentChanged, dependency),
            "An unrelated document edit restarted diagnostics.");

        Require(filter.ShouldRefresh(WorkspaceChangeKind.ProjectChanged, owner, editWillCapture: true),
            "An updated project reference did not refresh diagnostics.");
        var loading = filter.Current;
        Require(filter.ShouldRefresh(WorkspaceChangeKind.AdditionalDocumentAdded, dependency),
            "A linked page can add a new project owner.");
        original.Projects = loading.Projects = ImmutableHashSet.Create(owner);
        Require(filter.ShouldRefresh(WorkspaceChangeKind.DocumentChanged, dependency),
            "An out-of-order analysis hid an edit before the new graph was available.");
        filter.Current.Projects = ImmutableHashSet.Create(owner, dependency);
        original.Projects = ImmutableHashSet.Create(owner);
        Require(filter.ShouldRefresh(WorkspaceChangeKind.AdditionalDocumentChanged, dependency) &&
            !filter.ShouldRefresh(WorkspaceChangeKind.AnalyzerConfigDocumentChanged, other),
            "A superseded analysis replaced the latest project dependencies.");
        filter.Reset();
        Require(filter.ShouldRefresh(WorkspaceChangeKind.DocumentChanged, other),
            "A renamed page kept the project filter from its previous path.");
    }

    private static void VerifyCompletionCommitOwnership()
    {
        var typedSet = new CompletionSet();
        var stockSet = new CompletionSet();
        foreach (var command in new[] { VSConstants.VSStd2KCmdID.TAB, VSConstants.VSStd2KCmdID.RETURN })
        {
            Require(XamlBindingMemberCompletionProvider.OwnsCommit((uint)command, typedSet, typedSet),
                "The typed completion set did not handle its commit command.");
            Require(!XamlBindingMemberCompletionProvider.OwnsCommit((uint)command, stockSet, typedSet),
                "A stock completion set in a shared session must be handled by the WPF editor.");
        }
    }

    private static async Task VerifyProjectFixAsync(AnalyzerReference reference)
    {
        var host = MefHostServices.Create(MefHostServices.DefaultAssemblies.Add(typeof(Program).Assembly));
        using var workspace = new AdhocWorkspace(host);
        var root = AppContext.BaseDirectory;
        var path = Path.Combine(root, "Editor.xaml");
        var projectPath = Path.Combine(root, "QuickFixFixture.csproj");
        var storedXaml = EditorXaml.Replace("{Binding Name}", "{Binding DiskOnly}");
        var (solution, projectId, sourceId, configId) = AddProject(workspace.CurrentSolution, projectPath, path,
            storedXaml, CreateConfig(path));
        Require(workspace.TryApplyChanges(solution), "The workspace refused the fixture project.");
        solution = workspace.CurrentSolution;
        var project = solution.GetProject(projectId)!;
        var compilation = await project.GetCompilationAsync().ConfigureAwait(false);
        Require(compilation is not null, "The workspace did not produce a C# compilation.");
        var errors = compilation!.GetDiagnostics().Where(item => item.Severity == DiagnosticSeverity.Error).ToArray();
        Require(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(item => item.ToString())));

        var token = CancellationToken.None;
        var editorSelection = new TextSpan(EditorXaml.IndexOf("Binding Name", StringComparison.Ordinal), 0);
        var fix = await XamlBindingQuickFixProvider.FindProjectFixAsync(project, path, EditorXaml, editorSelection, token)
            .ConfigureAwait(false);
        Require(fix is not null, "No conversion was offered for the unsaved editor text.");
        Require(fix!.SourceSnapshot == EditorXaml, "The fix did not retain the editor snapshot.");
        Require(fix.AttributeSpan == new TextSpan(EditorXaml.IndexOf("Text=\"{Binding Name}\"", StringComparison.Ordinal),
            "Text=\"{Binding Name}\"".Length), "The fix did not select the exact attribute.");
        Require(fix.TryApply(EditorXaml, out var updated), "The fix refused the editor snapshot.");
        var expected = EditorXaml.Replace("<UserControl ", "<UserControl xmlns:tx=\"urn:typed-xaml\" ")
            .Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"",
                "d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\" tx:Scope.DataType=\"local:ViewModel\"")
            .Replace("{Binding Name}", "{tx:Bind Name, Mode=OneWay}");
        Require(updated == expected, "The fix produced an unexpected XAML edit.");
        Require(!fix.TryApply(storedXaml, out var unchanged) && unchanged == storedXaml,
            "The editor edit was applied to the different stored snapshot.");

        await RequireUnavailable(solution, Path.Combine(root, "Unknown.xaml"), "unknown XAML file").ConfigureAwait(false);
        await RequireUnavailable(solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path, enabled: false))),
            path, "project opt-out").ConfigureAwait(false);
        foreach (var valid in new[] { "", "Native", "native" })
        {
            var legacy = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path, backend: valid)));
            Require(XamlBindingQuickFixProvider.IsNativeProject(legacy.GetProject(projectId)!),
                "Expected editor support for the legacy backend value '" + valid + "'.");
        }
        foreach (var invalid in new[] { "SourceGen", "Unknown" })
            await RequireUnavailable(solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path, backend: invalid))),
                path, "unqualified backend " + invalid).ConfigureAwait(false);
        await RequireUnavailable(solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path, itemGroup: "Resource"))),
            path, "unqualified XAML item").ConfigureAwait(false);
        await RequireUnavailable(solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path, designTime: false))),
            path, "non-design-time compilation").ConfigureAwait(false);
        await RequireUnavailable(solution.WithDocumentText(sourceId, SourceText.From(ModelSource.Replace("string Name", "string Renamed"))),
            path, "renamed ViewModel property with identical XAML").ConfigureAwait(false);

        var typedXaml = EditorXaml.Replace("xmlns:x=", "xmlns:tx=\"urn:typed-xaml\" xmlns:x=")
            .Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"", "x:DataType=\"local:ViewModel\"")
            .Replace("{Binding Name}", "{tx:Bind Path=Naem, Mode=OneWay}");
        var typedSelection = new TextSpan(typedXaml.IndexOf("Naem", StringComparison.Ordinal), 0);
        var typedContext = solution.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage"))).GetProject(projectId)!;
        var typedFix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { typedContext },
            new[] { projectPath }, path, typedXaml, typedSelection, token).ConfigureAwait(false);
        Require(typedFix is { SuggestedMember: "Name" } && typedFix.TryApply(typedXaml, out var repaired) &&
            repaired == typedXaml.Replace("Path=Naem", "Path=Name"),
            "The editor did not offer the Native compiler's exact binding correction.");
        var vendorConfig = CreateConfig(path, itemGroup: "VendorOwned", migrationSidecar: "TypedXamlMigrationPage")
            .Replace("AdditionalFiles.TargetPath = Editor.xaml", "AdditionalFiles.TargetPath = Vendor/Analyzer.input")
            .Replace("_TypedXamlMigrationContext.TargetPath = Editor.xaml", "_TypedXamlMigrationContext.TargetPath = Linked/CustomerView.xaml");
        var vendorProject = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(vendorConfig)).GetProject(projectId)!;
        var vendorConversion = await XamlBindingQuickFixProvider.FindProjectFixAsync(vendorProject, path, EditorXaml,
            editorSelection, token).ConfigureAwait(false);
        Require(vendorConversion is not null && vendorConversion.TryApply(EditorXaml, out var vendorEdit) && vendorEdit == expected,
            "A linked WPF page already owned by another analyzer lost its stock binding conversion.");
        var vendorTypo = await XamlBindingQuickFixProvider.FindProjectFixAsync(vendorProject, path, typedXaml,
            typedSelection, token).ConfigureAwait(false);
        Require(vendorTypo is { SuggestedMember: "Name" } && vendorTypo.TryApply(typedXaml, out var vendorRepair) &&
            vendorRepair == typedXaml.Replace("Path=Naem", "Path=Name"),
            "The first typed marker in an analyzer-owned page lost its binding correction.");
        await RequireUnavailable(solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "VendorOwned"))), path, "vendor file without WPF participation").ConfigureAwait(false);
        await RequireUnavailable(solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(vendorConfig.Replace(
            "_TypedXamlMigrationContext.TargetPath = Linked/CustomerView.xaml", "_TypedXamlMigrationContext.TargetPath ="))),
            path, "migration sidecar missing its own logical path").ConfigureAwait(false);

        var dictionaryContext = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "VendorOwned", migrationSidecar: "TypedXamlMigrationResourceDictionary")));
        await RequireUnavailable(dictionaryContext, path, "classless dictionary role").ConfigureAwait(false);
        const string dictionaryMarkup = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:QuickFixFixture">
                <DataTemplate x:Key="Header" x:DataType="local:ViewModel">
                    <TextBlock Text="{tx:Bind Naem}" ToolTip="{Binding Name}" />
                </DataTemplate>
            </ResourceDictionary>
            """;
        var dictionarySelection = new TextSpan(dictionaryMarkup.IndexOf("Naem", StringComparison.Ordinal), 0);
        var selectedDictionary = solution.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "WxsgNativeResourceDictionary")));
        foreach (var state in new[] { selectedDictionary, dictionaryContext })
        {
            var dictionaryProject = state.GetProject(projectId)!;
            var repair = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { dictionaryProject },
                new[] { projectPath }, path, dictionaryMarkup, dictionarySelection, token).ConfigureAwait(false);
            Require(repair is { SuggestedMember: "Name" } && repair.TryApply(dictionaryMarkup, out var repairedDictionary) &&
                repairedDictionary == dictionaryMarkup.Replace("{tx:Bind Naem}", "{tx:Bind Name}"),
                "A typed dictionary binding should repair only the selected member.");
            var ordinary = new TextSpan(dictionaryMarkup.IndexOf("Binding Name", StringComparison.Ordinal), 0);
            Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(dictionaryProject, path, dictionaryMarkup,
                ordinary, token).ConfigureAwait(false) is null, "Ordinary bindings in dictionaries must remain manual.");
        }

        var selectedPage = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", migrationSidecar: "TypedXamlMigrationResourceDictionary")))
            .GetProject(projectId)!;
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(selectedPage, path, typedXaml,
                typedSelection, token).ConfigureAwait(false) is { SuggestedMember: "Name" },
            "A migration role shadowed an explicitly selected Native page.");

        var partialXaml = typedXaml.Replace("Path=Naem", "Path=Stoc");
        var partialSelection = new TextSpan(partialXaml.IndexOf("Stoc", StringComparison.Ordinal) + "Stoc".Length, 0);
        var completion = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { typedContext },
            new[] { projectPath }, path, partialXaml, partialSelection, token).ConfigureAwait(false);
        Require(completion is { SuggestedMember: "StockReference", IsPrefixCompletion: true } &&
            completion.TryApply(partialXaml, out var completed) && completed == partialXaml.Replace("Path=Stoc", "Path=StockReference"),
            "The editor did not complete the property from the authored type scope.");

        foreach (var (target, memberPath, expectedMembers) in new[]
        {
            ("TextBlock", "Dis", new[] { "DisplayText", "DisplayTitle" }),
            ("TextBlock", "Owner.Dis", new[] { "DisplayText", "DisplayTitle" }),
            ("TextBox", "Dis", new[] { "DisplayText" })
        })
        {
            var markup = typedXaml.Replace("TextBlock", target).Replace("Path=Naem, Mode=OneWay", memberPath);
            var caret = markup.IndexOf(memberPath + "}", StringComparison.Ordinal) + memberPath.Length;
            var members = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext },
                new[] { projectPath }, path, markup, caret, token).ConfigureAwait(false);
            Require(members is not null && members.Members.SequenceEqual(expectedMembers) &&
                markup.Substring(members.Span.Start, members.Span.Length) == "Dis",
                "List Members did not honor the terminal receiver, editable target and authored replacement span: " + memberPath);
        }


        var example = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", """
            <TextBlock Text="{tx:Format 'Ready {{Count}} {Owner.DisplayText}'}" />
            <TextBlock Text="{tx:Expression 'CanEdit ? &quot;Yes&quot; : &quot;No&quot;'}" />
            <TextBlock Text="{Binding Name}" />
            <TextBlock xmlns:tx="urn:foreign" Text="{tx:Bind Skipped}" />
            <!-- <TextBlock Text="{tx:Bind Comment}" /> -->
            """);
        var colored = await XamlExpressionColors.FindAsync(new[] { typedContext }, new[] { projectPath },
            path, SourceText.From(example), token).ConfigureAwait(false);
        Require(colored.All(t => t.Kind.StartsWith("TypedXaml.", StringComparison.Ordinal)) &&
            colored.Any(t => t.Kind == XamlExpressionFormats.Identifier) &&
            colored.Any(t => t.Kind == XamlExpressionFormats.String) &&
            typeof(XamlExpressionFormats).GetNestedTypes(BindingFlags.NonPublic)
                .Count(t => t.BaseType?.Name == "ClassificationFormatDefinition") == 8,
            "Typed expression tokens should use their own customizable XAML classifications.");
        var pieces = colored.Select(c => example.Substring(c.Span.Start, c.Span.Length)).ToArray();
        Require(pieces.SequenceEqual(new[] { "{", "tx:Format", "{", "Owner", "DisplayText", "}", "}",
                "{", "tx:Expression", "CanEdit", "&quot;Yes&quot;", "&quot;No&quot;", "}" }),
            "Colors should cover only typed expression tokens, preserving entities and escaped braces: " + string.Join(", ", pieces));
        Require(colored[0].Kind == colored[6].Kind && colored[2].Kind == colored[5].Kind &&
            colored[0].Kind != colored[2].Kind, "Nested typed braces should use the matching editor pair levels.");

        foreach (var (attribute, expectedMembers) in new[]
        {
            ("""Text="{tx:Format 'For {Name}, {Owner.Dis|:D2}'}" """, new[] { "DisplayText", "DisplayTitle" }),
            ("""Text="{tx:Format Pattern='Value {Dis|}'}" """, new[] { "DisplayText", "DisplayTitle" }),
            ("""Text="{tx:Expression 'CanEdit ? Owner.Dis| : Name'}" """, new[] { "DisplayText", "DisplayTitle" }),
            ("""Visibility="{tx:Visible Owner.Can|}" """, new[] { "CanEdit" }),
            ("""Visibility="{tx:Visible 'Owner is { Can|: true }'}" """, new[] { "CanEdit" }),
            ("""Visibility="{tx:Visible 'Owner is { Name.Len|: > 0 }'}" """, new[] { "Length" }),
            ("""Visibility="{tx:Visible 'Owner is not { Name: { Len| } }'}" """, new[] { "Length" }),
            ("""Text="{tx:Expression 'Owner switch { { Name.Len|: > 0 } => Name, _ => null }'}" """, new[] { "Length" }),
            ("""Text="{= Owner is { Name: { Len|: > 0 } } ? Name : null}" """, new[] { "Length" }),
            ("""Visibility="{tx:Visible 'Owner is { Missing: { Can| } }'}" """, Array.Empty<string>()),
            ("""Visibility="{tx:Visible 'Owner is { Name: Dis| }'}" """, Array.Empty<string>()),
            ("""Visibility="{tx:Visible 'Owner is { Name: { Dis| } }'}" """, Array.Empty<string>()),
            ("""IsEnabled="{tx:Not Can|}" """, new[] { "CanEdit" }),
            ("""Text="{tx:Format 'Dis| {Name}'}" """, Array.Empty<string>()),
            ("""Text="{tx:Format '{{Dis|}} {Name}'}" """, Array.Empty<string>()),
            ("""Text="{tx:Format '{Name:Dis|}'}" """, Array.Empty<string>()),
            ("""Text="{tx:Format '{Unknown.Dis|}'}" """, Array.Empty<string>()),
            ("""Text="{tx:Expression 'Name + &quot;Dis|&quot;'}" """, Array.Empty<string>()),
            ("""Text="{Binding Owner.Dis|}" """, Array.Empty<string>()),
            ("""Text="{tx:Bind Name, FallbackValue=Dis|}" """, Array.Empty<string>()),
            ("""Text="{other:Format '{Dis|}'}" xmlns:other="urn:other" """, Array.Empty<string>())
        })
        {
            var marked = typedXaml.Replace("""Text="{tx:Bind Path=Naem, Mode=OneWay}" """, attribute);
            var caret = marked.IndexOf('|');
            Require(caret > 0, "Test must contain the caret.");
            var markup = marked.Remove(caret, 1);
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext },
                new[] { projectPath }, path, markup, caret, token).ConfigureAwait(false);
            Require(expectedMembers.Length == 0 ? list is null :
                list is not null && list.Members.SequenceEqual(expectedMembers) &&
                list.Span.End == caret && list.Span.Length == 3, "Unexpected expression completion in " + attribute);
        }
        foreach (var itemsBinding in new[] { "{Binding Rows}", "{tx:Bind Rows}" })
        {
            foreach (var (body, rowBinding) in new[]
            {
                ("""<DataGrid ItemsSource="ROWS"><DataGrid.Columns><DataGridTextColumn Binding="CELL" /></DataGrid.Columns></DataGrid>""",
                    "{tx:Bind Lab}"),
                ("""<ListBox ItemsSource="ROWS"><ListBox.ItemTemplate><DataTemplate><TextBlock Text="CELL" /></DataTemplate></ListBox.ItemTemplate></ListBox>""",
                    "{tx:Bind Path='Lab', Mode=OneWay}")
            })
            {
                var markup = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""",
                    body.Replace("ROWS", itemsBinding).Replace("CELL", rowBinding));
                var caret = markup.IndexOf("Lab", StringComparison.Ordinal) + 3;
                var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext },
                    new[] { projectPath }, path, markup, caret, token).ConfigureAwait(false);
                Require(list is not null && list.Members.SequenceEqual(new[] { "LabelCode", "LabelText" }) &&
                    markup.Substring(list.Span.Start, list.Span.Length) == "Lab",
                    "Expected row properties for " + body + " with " + itemsBinding + ", got " +
                    (list is null ? "no member list" : string.Join(", ", list.Members)));
            }
        }

        var tooltipText = typedXaml.Replace("Path=Naem, Mode=OneWay", "Owner.Name");
        var hovered = tooltipText.IndexOf("Owner.Name", StringComparison.Ordinal) + "Owner.".Length;
        var info = await XamlPropertyQuickInfoProvider.FindAsync(new[] { typedContext }, new[] { projectPath },
            path, tooltipText, hovered, token).ConfigureAwait(false);
        Require(info is { } tip && tip.Span == new TextSpan(hovered, 4) &&
            tip.Content == "string ViewModel.Name" + Environment.NewLine + "Equipment display name.",
            "Expected a typed property signature and documentation, got " + info?.Content);
        if (Environment.GetEnvironmentVariable("TYPED_XAML_MEASURE_LOOKUPS") == "1")
            await MeasureLookupsAsync(typedContext, projectPath, path, tooltipText, token).ConfigureAwait(false);
        var ownerInfo = await XamlPropertyQuickInfoProvider.FindAsync(new[] { typedContext }, new[] { projectPath },
            path, tooltipText, hovered - "Owner.".Length, token).ConfigureAwait(false);
        Require(ownerInfo?.Content == "ViewModel ViewModel.Owner", "Hover must follow the caret within the same binding.");

        var statusModel = ModelSource + """
            namespace QuickFixFixture
            {
                public sealed class LookupModel : System.ComponentModel.INotifyDataErrorInfo
                {
                    public string Name => "";
                    public LookupModel Owner => this;
                    public System.Threading.Tasks.Task<string> LookupTask => System.Threading.Tasks.Task.FromResult(Name);
                    public bool HasErrors => false;
                    public System.Collections.IEnumerable GetErrors(string name) => null;
                    public event System.EventHandler<System.ComponentModel.DataErrorsChangedEventArgs> ErrorsChanged { add { } remove { } }
                }
            }
            """;
        var lookup = typedContext.Solution.WithDocumentText(sourceId, SourceText.From(statusModel)).GetProject(projectId)!;
        foreach (var (head, member) in new[] { ("Error ", "Name"), ("Async Owner.", "LookupTask") })
        {
            var markup = typedXaml.Replace("local:ViewModel", "local:LookupModel")
                .Replace("tx:Bind Path=Naem, Mode=OneWay", "tx:" + head + member);
            var position = markup.IndexOf(member + "}", StringComparison.Ordinal);
            var partialMarkup = markup.Remove(position + 3, member.Length - 3);
            var suggestions = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { lookup },
                new[] { projectPath }, path, partialMarkup, position + 3, token).ConfigureAwait(false);
            Require(suggestions?.Span == new TextSpan(position, 3) && suggestions.Members.SequenceEqual(new[] { member }),
                "Missing member completion for tx:" + head);
            var hover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { lookup },
                new[] { projectPath }, path, markup, position, token).ConfigureAwait(false);
            Require(hover?.Content.Contains("LookupModel." + member) == true, "Missing Quick Info for tx:" + head);
        }
        var nameDefinition = await XamlBindingNavigation.FindDefinitionAsync(new[] { typedContext }, new[] { projectPath },
            path, tooltipText, new TextSpan(hovered, 0), token).ConfigureAwait(false);
        Require(nameDefinition is not null && nameDefinition.Text.ToString(nameDefinition.Span) == "Name" &&
            nameDefinition.Matches(ModelSource), "Go to Definition must resolve the current symbol after hover.");
        var revisedDocs = typedContext.Solution.WithDocumentText(sourceId,
            SourceText.From(ModelSource.Replace("Equipment display name.", "Updated equipment summary."))).GetProject(projectId)!;
        var revisedInfo = await XamlPropertyQuickInfoProvider.FindAsync(new[] { revisedDocs }, new[] { projectPath },
            path, tooltipText, hovered, token).ConfigureAwait(false);
        Require(revisedInfo?.Content == "string ViewModel.Name" + Environment.NewLine + "Updated equipment summary.",
            "Editing model documentation must refresh hover even when the XAML is unchanged.");
        var shiftedHover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { typedContext }, new[] { projectPath },
            path, "   " + tooltipText, hovered + 3, token).ConfigureAwait(false);
        Require(shiftedHover?.Span == new TextSpan(hovered + 3, 4), "Hover must use the latest unsaved XAML offsets.");
        Require(await XamlPropertyQuickInfoProvider.FindAsync(new[] { typedContext }, new[] { projectPath },
            path, tooltipText.Replace("tx:Bind", "Binding"), hovered, token).ConfigureAwait(false) is null &&
            XamlPropertyQuickInfoProvider.Summary("<member><summary>Can <see langword='null'/> be used?</summary></member>") == "Can null be used?" &&
            XamlPropertyQuickInfoProvider.Summary("<member><summary>") == "",
            "Quick Info must ignore stock WPF and handle malformed or inline XML documentation.");

        var missingImport = tooltipText.Replace("xmlns:tx=\"urn:typed-xaml\" ", "").Replace("Owner.Name", "Owner.Na");
        var caretForImport = missingImport.IndexOf("Owner.Na", StringComparison.Ordinal) + "Owner.Na".Length;
        // Visual Studio adds the schema reference to the design-time compilation.
        // Its suggested tx prefix does not exist in a normal command-line build.
        var schema = CSharpCompilation.Create("TypedXaml.Wpf.DesignTime",
            new[] { CSharpSyntaxTree.ParseText("""[assembly: System.Windows.Markup.XmlnsPrefix("urn:typed-xaml", "tx")]""") },
            typedContext.MetadataReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = schema.Emit(image, cancellationToken: token);
        Require(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var withSchema = typedContext.AddMetadataReference(MetadataReference.CreateFromImage(image.ToArray()));
        var importMembers = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { withSchema },
            new[] { projectPath }, path, missingImport, caretForImport, token).ConfigureAwait(false);
        var withPrefix = missingImport.Replace("<UserControl ", "<UserControl xmlns:tx=\"urn:typed-xaml\" ");
        Require(importMembers?.WithImport("Name") is { } combined && combined.Edits.Length == 2 &&
            combined.TryApply(missingImport, out var imported) && imported == withPrefix.Replace("Owner.Na", "Owner.Name") &&
            !combined.TryApply(missingImport + " ", out _), "Completion must add the missing prefix and member together.");
        var action = await XamlBindingQuickFixProvider.FindProjectFixAsync(withSchema, path,
            missingImport, new TextSpan(caretForImport, 0), token).ConfigureAwait(false);
        Require(action is { ImportsTypedNamespace: true } && action.TryApply(missingImport, out var declared) &&
            declared == withPrefix, "Import Quick Action must change only the root declaration.");
        var usingGlobal = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", projectAliases: "tx=urn:typed-xaml"))).GetProject(projectId)!;
        Require(await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { usingGlobal }, new[] { projectPath },
            path, missingImport, caretForImport, token).ConfigureAwait(false) is { Import: null } configured &&
            configured.Members.Contains("Name"), "A configured prefix should never produce a redundant local import.");

        var attached = missingImport.Replace("""<TextBlock Text="{tx:Bind Owner.Na}" />""",
            """<StackPanel><Label tx:Label.For="Ed"/><TextBox x:Name="Editor"/></StackPanel>""");
        var attachedMembers = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext },
            new[] { projectPath }, path, attached, attached.IndexOf("Ed\"", StringComparison.Ordinal) + 2, token).ConfigureAwait(false);
        Require(attachedMembers?.WithImport("Editor") is { } labelFix &&
            labelFix.TryApply(attached, out var labeled) && labeled.Contains("tx:Label.For=\"Editor\"") &&
            labeled.Contains("xmlns:tx=\"urn:typed-xaml\""), "An unbound attached property should support a combined import.");

        var foreign = missingImport.Replace("<TextBlock ", "<TextBlock xmlns:tx=\"urn:another\" ");
        Require(await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext }, new[] { projectPath },
            path, foreign, foreign.IndexOf("Owner.Na", StringComparison.Ordinal) + 8, token).ConfigureAwait(false) is null,
            "Never repurpose a locally bound prefix.");

        var implicitContext = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true))).GetProject(projectId)!;
        var olderProperties = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, selectionShorthand: false, forms: false))).GetProject(projectId)!;
        var forms22 = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, advancedForms: false))).GetProject(projectId)!;
        var resourceProject = selectedDictionary.GetProject(projectId)!;
        var compact = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, implicitExtensions: true)
                .Replace("is_global = true", "is_global = true\nbuild_property.TypedXamlCompact = true")))
            .WithDocumentText(sourceId, SourceText.From(ModelSource.Replace("public bool CanReturn => true;",
                "public bool CanReturn => true; public ViewModel Draft { get; }")))
            .GetProject(projectId)!;
        await CheckAttribute(implicitContext, """<DataGrid ItemsSource="{tx:Bind Rows}"><Column Bind="La|" /></DataGrid>""", "LabelCode", "LabelText");
        await CheckAttribute(typedContext, """<DataGrid ItemsSource="{tx:Bind Rows}"><DataGrid.Columns><tx:Column Bind="La|" /></DataGrid.Columns></DataGrid>""", "LabelCode", "LabelText");
        await CheckAttribute(typedContext, """<DataGrid ItemsSource="{tx:Bind Rows}"><Column Bind="La|" /></DataGrid>""");
        await CheckAttribute(implicitContext, """<DataGrid ItemsSource="{tx:Bind Rows}"><local:Column Bind="La|" /></DataGrid>""");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Header="Owner" Bind="Draft.Na|" /></DataGrid>""", "Name");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="|" IsReadOnly="False"/></DataGrid>""", "LabelCode", "LabelText");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Draft.Na|" IsReadOnly="False"/></DataGrid>""", "Name");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Draft.Sta|" Editable="True"/></DataGrid>""", "Status");
        await CheckAttribute(compact, """<tx:If When="{Bind CanEdit}"><TextBlock Text="{Bind Disp|}"/></tx:If>""", "DisplayText", "DisplayTitle");
        await CheckAttribute(compact, """<tx:For Each="{Bind Rows}"><TextBlock Text="{Bind Lab|}"/></tx:For>""", "LabelCode", "LabelText");
        await CheckAttribute(compact, """<Border tx:Load="{Bind CanEdit}"><TextBlock Text="{Bind Disp|}"/></Border>""", "DisplayText", "DisplayTitle");
        var toolkit = compact.Solution.WithDocumentText(sourceId, SourceText.From(ModelSource.Replace("CheckoutRow[]", "ToolkitColumnRow[]")
                .Replace("new CheckoutRow[0]", "new ToolkitColumnRow[0]"))).GetProject(projectId)!
            .AddMetadataReferences(new[]
            {
                MetadataReference.CreateFromFile(typeof(ToolkitColumnRow).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).Assembly.Location),
                MetadataReference.CreateFromFile(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "netstandard.dll"))
            });
        await CheckAttribute(toolkit, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="|" IsReadOnly="False"/></DataGrid>""", "Borrower", "Quantity", "Returned", "Verified");
        await CheckAttribute(toolkit, """<DataGrid ItemsSource="{tx:Bind Rows}"><DataGrid.Columns><tx:Column IsReadOnly="False" Bind="|"/></DataGrid.Columns></DataGrid>""", "Borrower", "Quantity", "Returned", "Verified");
        await CheckAttribute(toolkit, """<DataGrid ItemsSource="{Bind Rows}"><Column Editable="True" Bind="|"/></DataGrid>""", "Borrower", "Quantity", "Returned", "Verified");
        await CheckAttribute(toolkit, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Sta|"/></DataGrid>""", "Status");

        const string typoPage = """<UserControl x:Class="QuickFixFixture.View" DataType="ViewModel"><DataGrid ItemsSource="{Bind Rows}"><Column Bind="Borower" IsReadOnly="False"/></DataGrid></UserControl>""";
        var columnFix = await XamlBindingQuickFixProvider.FindProjectFixAsync(toolkit, path, typoPage,
            new TextSpan(typoPage.IndexOf("Borower", StringComparison.Ordinal), 0), token);
        Require(columnFix is not null && columnFix.TryApply(typoPage, out var correctedColumn) &&
            correctedColumn == typoPage.Replace("Borower", "Borrower"),
            "Repair a compact column against a generated Toolkit setter without changing the grid.");

        var shortPage = """<UserControl x:Class="QuickFixFixture.View" DataType="ViewModel"><DataGrid ItemsSource="{Bind Rows}"><Column Bind="La" /></DataGrid></UserControl>""";
        var shortCaret = shortPage.IndexOf("La\"", StringComparison.Ordinal) + 2;
        var shortResult = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { compact },
            new[] { projectPath }, path, shortPage, shortCaret, token);
        Require(shortResult is { Import: null } && shortResult.Members.SequenceEqual(new[] { "LabelCode", "LabelText" }),
            "A compact page should infer the local type, row and namespaces without a redundant import.");

        var complete = shortPage.Replace("Bind=\"La\"", "Bind=\"LabelText\"");
        var columnOffset = complete.IndexOf("LabelText", StringComparison.Ordinal);
        var hit = await XamlBindingNavigation.FindDefinitionAsync(new[] { compact }, new[] { projectPath },
            path, complete, new TextSpan(columnOffset + 1, 0), token);
        Require(hit is not null && hit.Text.ToString(hit.Span) == "LabelText", "Compact columns should navigate to a row property.");
        var columnDeclaration = await XamlBindingNavigation.FindPropertiesAsync(compact.Solution, hit!.Path, () => hit.Text, hit.Span, token);
        var plan = await XamlRenamePlan.CreateAsync(columnDeclaration, await XamlBindingNavigation.FindConsumersAsync(columnDeclaration, token),
            new System.Collections.Generic.Dictionary<string, SourceText?> { [path] = SourceText.From(complete) }, "EquipmentTitle", token);
        Require(plan.CanApply && plan.Files.Single(f => f.Path == path).After.ToString() == complete.Replace("LabelText", "EquipmentTitle"),
            "Compact column paths should follow a row-property rename. " + plan.Preview);
        var editPage = complete.Replace("""<Column Bind="LabelText" />""",
            """<DataGrid.Columns><tx:Column Bind="LabelText" IsReadOnly="False"/><Column IsReadOnly="False" Bind="LabelText"/></DataGrid.Columns>""");
        foreach (var offset in new[] { editPage.IndexOf("LabelText", StringComparison.Ordinal), editPage.LastIndexOf("LabelText", StringComparison.Ordinal) })
        {
            var destination = await XamlBindingNavigation.FindDefinitionAsync(new[] { compact }, new[] { projectPath },
                path, editPage, new TextSpan(offset + 1, 0), token);
            Require(destination?.SameDeclaration(hit!) == true, "Both editable column spellings must navigate to the same declaration.");
        }
        var editablePlan = await XamlRenamePlan.CreateAsync(columnDeclaration, await XamlBindingNavigation.FindConsumersAsync(columnDeclaration, token),
            new Dictionary<string, SourceText?> { [path] = SourceText.From(editPage) }, "EquipmentTitle", token);
        Require(editablePlan.CanApply && editablePlan.Files.Single(f => f.Path == path).After.ToString() == editPage.Replace("LabelText", "EquipmentTitle"),
            "Rename must preserve both editable column declarations. " + editablePlan.Preview);

        async Task CheckAttribute(Project project, string body, params string[] expected)
        {
            var markup = project == resourceProject
                ? dictionaryMarkup.Substring(0, dictionaryMarkup.IndexOf("<DataTemplate", StringComparison.Ordinal)) +
                    body + "</ResourceDictionary>"
                : typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", body);
            var at = markup.IndexOf('|');
            var tag = markup.Substring(0, at);
            Require(XamlBindingMemberCompletionProvider.TryGetTrigger(tag.Substring(tag.LastIndexOf('<') + 1),
                typedCharacter: false, out var attributeName), "List Members should accept " + body);
            var result = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { project },
                new[] { projectPath }, path, markup.Remove(at, 1), at, token, attributeName).ConfigureAwait(false);
            var members = result?.Members.ToArray() ?? Array.Empty<string>();
            Require(members.SequenceEqual(expected) && result?.Import is null &&
                (result is null || result.Span.Contains(new TextSpan(at, 0))),
                "Unexpected attribute suggestions for " + body + " [" + string.Join(", ", members) + "]");
        }
        var extensionContext = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitExtensions: true))).GetProject(projectId)!;
        VerifyProjectOptOut(compact, implicitContext, extensionContext, typedContext, path);
        await VerifyTemplatePartsAsync(resourceProject, projectPath, path, token);
        // Slider accepts any FrameworkElement for its selection range, including a Track.
        await CheckAttribute(typedContext, """<ControlTemplate TargetType="Slider"><Track x:Name="PART_|"/></ControlTemplate>""",
            "PART_SelectionRange", "PART_Track");
        await CheckAttribute(typedContext, """<ControlTemplate TargetType="Slider"><Border x:Name="PART_|"/></ControlTemplate>""",
            "PART_SelectionRange");
        await CheckAttribute(implicitContext, """<Template TargetType="Slider"><Track Name="PART_T|"/></Template>""", "PART_Track");
        await CheckAttribute(typedContext, """<Template TargetType="Slider"><Track Name="PART_T|"/></Template>""");
        await CheckAttribute(typedContext, """<Button x:Name="PART_|"/>""");
        await VerifyCompactSyntaxAsync(implicitContext, olderProperties, forms22, extensionContext, typedContext, path, typedXaml, token);
        var patternPage = SourceText.From("""
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:tx="urn:typed-xaml">
              <TextBlock Text="{= Owner switch { { Name.Length: > 0 } => Name, _ => &quot;—&quot; }}" />
              <TextBlock Visibility="{Visible 'Owner is not { Name: null }'}" />
              <TextBlock Text="{tx:TemplateBind Code = 'IsEnabled ? Content : null'}" />
              <TextBlock xmlns="urn:foreign" Text="{Bind Shadowed}" />
              <TextBlock Text="{Binding Stock}" />
            </StackPanel>
            """);
        var patternColors = await XamlExpressionColors.FindAsync(new[] { extensionContext }, new[] { projectPath },
            path, patternPage, token).ConfigureAwait(false);
        var keywords = patternColors.Where(c => c.Kind == XamlExpressionFormats.Keyword)
            .Select(c => patternPage.ToString(c.Span)).ToArray();
        Require(keywords.SequenceEqual(new[] { "=", "switch", "_", "Visible", "is", "not", "null", "tx:TemplateBind", "null" }) &&
            patternColors.Any(c => c.Kind == XamlExpressionFormats.String && patternPage.ToString(c.Span) == "&quot;—&quot;") &&
            patternColors.Any(c => c.Kind == XamlExpressionFormats.Identifier && patternPage.ToString(c.Span) == "Length") &&
            !patternColors.Any(c => patternPage.ToString(c.Span) is "Shadowed" or "Stock" or "Code"),
            "Expected keyword and XML entity classification within typed patterns, got " + string.Join(", ", keywords));
        var optOutColors = await XamlExpressionColors.FindAsync(new[] { typedContext }, new[] { projectPath },
            path, patternPage, token).ConfigureAwait(false);
        Require(!optOutColors.Any(c => patternPage.ToString(c.Span) == "Visible"),
            "Implicit extension highlighting must respect the project setting.");
        await CheckAttribute(extensionContext, """<TextBlock Text="{Bind Path='Owner.Na|', Mode=OneWay}" />""", "Name");
        await CheckAttribute(extensionContext, """<Button Click="{Call Sa|}" />""", "SaveAsync");
        await CheckAttribute(extensionContext, """<Button Click="{Call Edit(Owner.Na|" />""", "Name");
        await CheckAttribute(extensionContext, """<Button Visibility="{Visible Owner.Can|}" />""", "CanEdit");
        await CheckAttribute(extensionContext, """<Button Visibility="{Visible 'Owner is { Can|: true }'}" />""", "CanEdit");
        await CheckAttribute(typedContext, """<Button Visibility="{Visible 'Owner is { Can|: true }'}" />""");
        await CheckAttribute(typedContext, """<Button Visibility="{tx:Visible 'Owner is { Name: { Len|'}" />""", "Length");
        await CheckAttribute(extensionContext, """<TextBlock Text="{tx:Bind Owner.Na|}" />""", "Name");
        await CheckAttribute(extensionContext, """<TextBlock Text="{Bind Owner.Na|}" xmlns="urn:foreign" />""");
        await CheckAttribute(extensionContext, "<StackPanel Spa| />");
        await CheckAttribute(implicitContext, """<TextBlock Text="{Bind Owner.Na|}" />""");
        await CheckAttribute(typedContext, """<Button Click="{Call Sa|}" />""");
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("Button Click=\"{Call Edit(", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Text=\"{Bind Owner.", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Text=\"{bind Owner.", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Text=\"{}{Bind Owner.", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Text=\"{Binding Owner.", true),
            "Only the supported case-sensitive heads should trigger implicit completion.");

        var bareBinding = tooltipText.Replace("xmlns:tx=\"urn:typed-xaml\" ", "").Replace("{tx:Bind ", "{Bind ");
        var nameStart = bareBinding.IndexOf("Owner.Name", StringComparison.Ordinal) + "Owner.".Length;
        var bareInfo = await XamlPropertyQuickInfoProvider.FindAsync(new[] { extensionContext }, new[] { projectPath },
            path, bareBinding, nameStart, token).ConfigureAwait(false);
        Require(bareInfo is { } bareTip && bareTip.Span == new TextSpan(nameStart, 4) && bareTip.Content == info?.Content &&
            await XamlPropertyQuickInfoProvider.FindAsync(new[] { typedContext }, new[] { projectPath },
                path, bareBinding, nameStart, token).ConfigureAwait(false) is null,
            "Bare hover must use the authored span and require the project opt-in.");
        var bareList = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { extensionContext },
            new[] { projectPath }, path, bareBinding, nameStart + 2, token).ConfigureAwait(false);
        Require(bareList is { Import: null } && bareList.Members.Contains("Name") &&
            bareList.Span == new TextSpan(nameStart, 4), "Prefix-free completion should never add xmlns:tx.");
        var bareTypo = bareBinding.Replace("Owner.Name", "Owner.Naem");
        var bareFix = await XamlBindingQuickFixProvider.FindProjectFixAsync(extensionContext, path, bareTypo,
            new TextSpan(nameStart, 0), token).ConfigureAwait(false);
        Require(bareFix is { SuggestedMember: "Name" } && bareFix.TryApply(bareTypo, out var bareRepaired) &&
            bareRepaired == bareBinding, "A bare binding repair must preserve the spelling and omit xmlns:tx.");

        await CheckAttribute(implicitContext, "<StackPanel Spa| />", "Spacing");
        await CheckAttribute(implicitContext, "<Grid | />", "AutoRows", "ColumnSpacing", "Columns", "LabelPosition", "LiveEditing",
            "MinColumnWidth", "RowSpacing", "Rows", "Spacing", "StackBelow");
        await CheckAttribute(forms22, "<Grid | />", "AutoRows", "ColumnSpacing", "Columns", "RowSpacing", "Rows", "Spacing", "StackBelow");
        await CheckAttribute(forms22, "<TextBox Lab| />", "Label");
        await CheckAttribute(forms22, "<ComboBox Lab| />");
        await CheckAttribute(forms22, "<Button Sho| />", "Shortcut", "ShowBusy");
        await CheckAttribute(implicitContext, """<Grid Columns="*,*" Min| />""");
        await CheckAttribute(implicitContext, """<Grid MinColumnWidth="220" Sta| />""");
        await CheckAttribute(implicitContext, """<Grid MinColumnWidth="220"><Button Ce| /></Grid>""");
        await CheckAttribute(implicitContext, """<Grid MinColumnWidth="220" Col| />""", "ColumnSpacing");
        await CheckAttribute(implicitContext, "<ComboBox Lab| />", "Label");
        await CheckAttribute(implicitContext, "<DatePicker Sho| />", "ShowValidation");
        await CheckAttribute(implicitContext, """<ComboBox tx:ComboBox.Label="_Type" Lab| />""");
        await CheckAttribute(implicitContext, """<Button ToolTip="Save" ShowS| />""");
        await CheckAttribute(implicitContext, "<ItemsControl Val| />", "ValidationSummary");
        await CheckAttribute(implicitContext, """<ItemsControl ItemsSource="{Binding Items}" Val| />""");
        await CheckAttribute(implicitContext, """<StackPanel><Grid x:Name="Editor"/><TextBox x:Name="EditorField"/><ItemsControl ValidationSummary="Ed|"/></StackPanel>""", "Editor");
        await CheckAttribute(typedContext, """<StackPanel><Grid x:Name="Editor"/><Button tx:Button.FocusFirstError="Ed|"/></StackPanel>""", "Editor");
        await CheckAttribute(forms22, """<StackPanel><Grid x:Name="Editor"/><Button FocusFirstError="Ed|"/></StackPanel>""");

        async Task CheckFormHover(Project project, string body, string name, string? expected)
        {
            var markup = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", body);
            var offset = markup.LastIndexOf(name, StringComparison.Ordinal);
            var result = await XamlPropertyQuickInfoProvider.FindAsync(new[] { project }, new[] { projectPath },
                path, markup, offset + 1, token);
            Require(expected is null ? result is null :
                result is { } tip && tip.Span == new TextSpan(offset, name.Length) && tip.Content.Contains(expected),
                "Unexpected form Quick Info for " + body);
        }
        const string labeledCombo = """<ComboBox Label="_Type" />""";
        await CheckFormHover(implicitContext, labeledCombo, "Label", "tx:ComboBox.Label");
        await CheckFormHover(forms22, labeledCombo, "Label", null);
        await CheckFormHover(typedContext, labeledCombo, "Label", null);
        await CheckFormHover(forms22, """<TextBox Label="_Type" />""", "Label", "tx:TextBox.Label");
        await CheckFormHover(typedContext, """<Grid xmlns:f="urn:typed-xaml" f:Grid.MinColumnWidth="220" />""",
            "f:Grid.MinColumnWidth", "tx:Grid.MinColumnWidth");
        await CheckFormHover(implicitContext, """<Grid xmlns:f="urn:other" f:Grid.MinColumnWidth="220" />""",
            "f:Grid.MinColumnWidth", null);
        await CheckFormHover(implicitContext, """<Button Hover.Background="Red" />""",
            "Hover.Background", "IsMouseOver");
        await CheckFormHover(typedContext, """<Button Hover.Background="Red" />""",
            "Hover.Background", null);
        await CheckFormHover(typedContext, """<Button tx:Focus.BorderBrush="Blue" />""",
            "tx:Focus.BorderBrush", "IsKeyboardFocusWithin");
        await CheckAttribute(implicitContext, """<Button Hover.Back| />""", "Background");
        await CheckAttribute(typedContext, """<Button tx:Focus.Border| />""", "BorderBrush", "BorderThickness");
        Require(XamlBindingMemberCompletionProvider.TryGetTrigger("Button Hover.", typedCharacter: true, out var stateAttr) && stateAttr,
            "Typing a dot after an inline state prefix should trigger property completion.");
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("tx:Case Is=\"", typedCharacter: true),
            "Typing the opening quote of tx:Case Is should trigger enum completion.");
        await CheckAttribute(compact, """<tx:Switch Value="{Bind Status}"><tx:Case Is="Active"><Border/></tx:Case><tx:Case Is="|"><Border/></tx:Case></tx:Switch>""",
            "Draft", "Retired");
        // Fuzz VSIX completion, QuickInfo, and syntax classification with malformed / mid-keystroke 2.10 XAML.
        string[] malformedBodies =
        [
            """<Button Hover.="Red" />""",
            """<Button Hover.="" />""",
            """<Button Hover.Back />""",
            """<Button tx:Focus.="" Transition="" />""",
            """<Border Background="#123" Hover.Background="{tx:Bind " Transition="150ms" />""",
            "<tx:Switch Value=\"{Bind \"><tx:Case Is=\"",
            """<tx:Switch Value="{Bind Status}"><tx:Case Is=""><Border/></tx:Case></tx:Switch>""",
            """<tx:Await Task="{Bind "><tx:Loaded><TextBlock Text="{Bind "/></tx:Loaded></tx:Await>""",
            """<tx:Await Task=""><tx:Loading/></tx:Await>""",
            """<tx:If When="{Bind "><TextBlock/><tx:Else></tx:Else></tx:If>""",
            """<tx:For Each="{Bind Rows}"><TextBlock Text="{Bind "/><tx:Empty></tx:Empty></tx:For>"""
        ];
        foreach (var broken in malformedBodies)
        {
            var brokenXaml = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", broken);
            var pos = brokenXaml.IndexOf(broken, StringComparison.Ordinal) + broken.Length / 2;
            _ = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { compact }, new[] { projectPath }, path, brokenXaml, pos, token, attributeName: false);
            _ = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { compact }, new[] { projectPath }, path, brokenXaml, pos, token, attributeName: true);
            _ = await XamlPropertyQuickInfoProvider.FindAsync(new[] { compact }, new[] { projectPath }, path, brokenXaml, pos, token);
            _ = await XamlExpressionColors.FindAsync(new[] { compact }, new[] { projectPath }, path, SourceText.From(brokenXaml), token);
        }
        await CheckAttribute(implicitContext, """<Grid RowSpacing="4" Spa| />""");
        await CheckAttribute(implicitContext, """<Grid Rows="Auto" Stack| />""");
        await CheckAttribute(implicitContext, "<Button Shor| />", "Shortcut");
        await CheckAttribute(implicitContext, """<Grid AutoRows="Auto"><TextBox | /></Grid>""",
            "ClearButton", "Label", "Placeholder", "Required", "SelectAllOnFocus", "ShowValidation", "Submit");
        await CheckAttribute(implicitContext, """<Grid Columns="*,*" tx:Grid.StackBelow="420"><Grid.Children><Button C| /></Grid.Children></Grid>""");
        await CheckAttribute(implicitContext, """<Grid><Grid.Resources><TextBox x:Key="Input" Lab| /></Grid.Resources></Grid>""");
        await CheckAttribute(implicitContext, "<Grid><TextBox | /></Grid>", "Cell", "ClearButton", "Column", "Label", "Placeholder", "Required", "Row", "SelectAllOnFocus", "ShowValidation", "Submit");
        await CheckAttribute(implicitContext, "<ScrollViewer | />", "AutoScroll");
        await CheckAttribute(implicitContext, "<TextBlock Sel| />", "Selectable");
        await CheckAttribute(implicitContext, "<ComboBox Sear| />", "Searchable");
        await CheckAttribute(implicitContext, "<Window Rem| />", "RememberPlacement");
        await CheckAttribute(implicitContext, "<ListBox | />", "DoubleClick", "EmptyText", "Loading", "ScrollToSelection", "SelectedItems", "Virtualize");
        var forms23 = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, collections: false))).GetProject(projectId)!;
        var collections24 = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true)
                .Replace("build_property._TypedXamlSupportsCollections25 = true", ""))).GetProject(projectId)!;
        const string importControls = """xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls" """;
        const string iconProbe = "<TextBox " + importControls + " Ic| />";
        await CheckAttribute(implicitContext, iconProbe);
        var controlsAssembly = CSharpCompilation.Create("TypedXaml.Wpf.Controls",
            new[] { CSharpSyntaxTree.ParseText("namespace TypedXaml.Wpf.Controls { public static class Input {} public static class ButtonStyle {} }") },
            implicitContext.MetadataReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var controlsImage = new MemoryStream();
        var controlsEmit = controlsAssembly.Emit(controlsImage, cancellationToken: token);
        Require(controlsEmit.Success, string.Join(Environment.NewLine, controlsEmit.Diagnostics));
        var withControls = implicitContext.AddMetadataReference(MetadataReference.CreateFromImage(controlsImage.ToArray()));
        await CheckAttribute(withControls, iconProbe, "Icon");
        await CheckAttribute(withControls, "<Button " + importControls + " Var| />", "Variant");
        await CheckAttribute(withControls, "<Button " + importControls + " Si| />", "Size");
        await CheckAttribute(withControls, "<Button Var| />");
        await CheckFormHover(withControls, "<Button " + importControls + " Icon='Save' />", "Icon", "ui:ButtonStyle.Icon");
        await CheckAttribute(withControls, "<TextBox Ic| />");
        await CheckAttribute(withControls, "<TextBox " + importControls + " Icon='Search' Ic| />");
        await CheckFormHover(withControls, "<TextBox " + importControls + " Icon='Search' />", "Icon", "ui:Input.Icon");
        await CheckFormHover(withControls, "<TextBox " + importControls + " ui:Input.Suffix='kg' />", "ui:Input.Suffix", "ui:Input.Suffix");

        const string queryGrid = """<DataGrid ItemsSource="{tx:Bind Rows}" Sea| />""";
        const string phaseImage = """<Image Source="{Binding Thumbnail}" Ph| />""";
        await CheckAttribute(compact, """<tx:If When="{Bind |}"><Border/></tx:If>""", "CanEdit");
        await CheckAttribute(compact, """<tx:For Each="{Bind Row|}"><Border/></tx:For>""", "Rows");
        await CheckAttribute(compact, """<tx:For Each="{Bind Rows}"><Border tx:Load="{Bind Can|}"/></tx:For>""", "CanReturn");
        await CheckAttribute(compact, """<tx:For Each="{Bind Rows}"><Image Source="{Binding Lab|}" Phase="1"/></tx:For>""", "LabelCode", "LabelText");
        await CheckAttribute(typedContext, """<Image tx:Image.Phase="1" Source="{Binding Path=Disp|}"/>""", "DisplayText", "DisplayTitle");
        await CheckAttribute(typedContext, """<Image Source="{Binding Disp|}"/>""");
        await CheckAttribute(implicitContext, """<Image Source="{Binding Disp|, Mode=OneWay}" Phase="1"/>""");
        await CheckAttribute(forms23, """<Image Source="{Binding Disp|}" Phase="1"/>""");
        await CheckAttribute(forms23, """<Image Tag="{Binding Name}" Source="{tx:Bind Disp|}"/>""", "DisplayText", "DisplayTitle");
        const string prefixedImage = """<Image xmlns:w="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Phase="1" Source="{w:Binding Disp|}"/>""";
        await CheckAttribute(implicitContext, prefixedImage, "DisplayText", "DisplayTitle");
        await CheckAttribute(forms23, prefixedImage);
        Require(!XamlBindingMemberCompletionProvider.InTypedAttribute("Image Source=\"{Binding ", true),
            "Typing an ordinary WPF binding should leave the stock completion session alone.");
        await VerifyControlFlowNavigationAsync(compact, projectPath, path, typedXaml, token);
        await CheckAttribute(implicitContext, phaseImage, "Phase");
        await CheckAttribute(forms23, phaseImage);
        await CheckAttribute(implicitContext, """<Image Source="{tx:Bind Name}" Ph| />""");
        await CheckFormHover(implicitContext, """<Image Source="{Binding Thumbnail}" Phase="1"/>""", "Phase", "tx:Image.Phase");
        await CheckAttribute(implicitContext, queryGrid, "Search", "SearchMembers");
        const string multiSort = """<ListView ItemsSource="{tx:Bind Rows}" SortBy="LabelText desc, La|" />""";
        await CheckAttribute(implicitContext, multiSort, "LabelCode");
        await CheckAttribute(collections24, multiSort);
        await CheckAttribute(collections24, """<ListView ItemsSource="{tx:Bind Rows}" SortBy="La|" />""", "LabelCode", "LabelText");
        await CheckAttribute(typedContext, """<ListView ItemsSource="{tx:Bind Rows}" tx:Items.GroupBy="LabelCode, La|" />""", "LabelText");
        const string liveSort = """<ListBox ItemsSource="{tx:Bind Rows}" SortBy="LabelText" Liv| />""";
        await CheckAttribute(implicitContext, liveSort, "LiveSorting");
        await CheckAttribute(collections24, liveSort);
        await CheckAttribute(compact, """<ListBox ItemsSource="{Bind Rows}" GroupBy="LabelCode" Filter="CanReturn" Liv| />""",
            "LiveFiltering", "LiveGrouping");
        await CheckAttribute(compact, """<ListBox ItemsSource="{Bind Rows}" Liv| />""");
        var beforeEditable = CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true)
            .Replace("build_property._TypedXamlSupportsEditableColumns = true", "");
        var withEditors = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(beforeEditable)).GetProject(projectId)!;
        var collections25 = solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            beforeEditable.Replace("build_property._TypedXamlSupportsColumnEditors = true", ""))).GetProject(projectId)!;
        const string lookupProbe = """<DataGrid ItemsSource="{tx:Bind Rows}"><Column Bind="LabelCode" Loo| /></DataGrid>""";
        await CheckAttribute(implicitContext, lookupProbe, "Lookup");
        await CheckAttribute(collections25, lookupProbe);
        var editProbe = lookupProbe.Replace("Loo|", "Edi|");
        await CheckAttribute(implicitContext, editProbe, "Editable", "Editor");
        await CheckAttribute(withEditors, editProbe, "Editor");
        await CheckAttribute(collections25, editProbe);
        await CheckAttribute(typedContext, editProbe.Replace("<Column", "<tx:Column"), "Editable", "Editor");
        await CheckAttribute(implicitContext, editProbe.Replace("Edi|", "IsReadOnly='False' Edi|"), "Editor");
        await CheckAttribute(implicitContext, editProbe.Replace("Edi|", "Editable='False' Edi|"));
        var editableColumn = editProbe.Replace("Edi|", "Editable='True'");
        await CheckFormHover(implicitContext, editableColumn, "Editable", "Column.Editable");
        await CheckFormHover(withEditors, editableColumn, "Editable", null);
        await CheckAttribute(implicitContext, lookupProbe.Replace("Loo|", "Lookup='{StaticResource Choices}' Sel|"), "SelectedValuePath");
        await CheckFormHover(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Lookup="{StaticResource Choices}"/></DataGrid>""",
            "Lookup", "collection from {StaticResource");
        var grid34 = compact.Solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, implicitExtensions: true)
                .Replace("is_global = true", "is_global = true\nbuild_property.TypedXamlCompact = true\nbuild_property._TypedXamlSupportsGrid34 = true")))
            .GetProject(projectId)!;
        var grid35 = typedContext.Solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", grid35: true)))
            .WithDocumentText(sourceId, SourceText.From(ModelSource.Replace("public bool CanEdit => true;",
                "public bool CanEdit => true; public bool HasChanges { get; set; } public bool? HasStatus { get; set; } public string Hash { get; set; }")))
            .GetProject(projectId)!;
        const string dirtyPanel = """<StackPanel xmlns:f="urn:typed-xaml" f:Form.IsDirty="{tx:Bind HasChanges}" />""";
        await CheckFormHover(grid35, dirtyPanel, "f:Form.IsDirty", "writable Boolean");
        await CheckFormHover(grid34, dirtyPanel, "f:Form.IsDirty", null);
        await CheckFormHover(grid35, dirtyPanel.Replace("StackPanel", "Button"), "f:Form.IsDirty", null);
        await CheckFormHover(grid35, dirtyPanel.Replace("urn:typed-xaml", "urn:other"), "f:Form.IsDirty", null);
        await CheckFormHover(grid35, dirtyPanel.Replace("StackPanel", "ScrollViewer"), "f:Form.IsDirty", "after saving");
        await CheckAttribute(grid35, dirtyPanel.Replace("HasChanges", "|"), "HasChanges");
        await CheckAttribute(grid35, dirtyPanel.Replace("HasChanges", "Owner.Has|"), "HasChanges");
        await CheckDirtySuggestion("Nmae", null);
        await CheckDirtySuggestion("Owner.HasStauts", null);
        await CheckDirtySuggestion("CanEidt", null);
        await CheckDirtySuggestion("HasChnages", "HasChanges");
        await CheckDirtySuggestion("Onwer.HasChanges", "Owner");
        async Task CheckDirtySuggestion(string misspelled, string? expected)
        {
            var markup = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""",
                dirtyPanel.Replace("HasChanges", misspelled));
            var scope = await XamlBindingQuickFixProvider.GetEditorInputAsync(grid35, path, markup, token)
                ?? throw new InvalidOperationException("Missing Form.IsDirty input.");
            var compiler = new TypedXaml.Wpf.Core.Native.WpfNativeBindingCompiler(false);
            var message = compiler.Prepare(scope.Input, scope.Compilation, scope.Options, token)
                .Diagnostics.Single(d => d.Id == "TX0215").Message;
            Require(expected is null ? !message.Contains("Did you mean") : message.Contains($"Did you mean '{expected}'?"),
                $"Unexpected Form.IsDirty correction for {misspelled}. {message}");
        }
        var oldGrid = grid35.Solution.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage"))).GetProject(projectId)!;
        await CheckAttribute(oldGrid, dirtyPanel.Replace("HasChanges", "Has|"));
        await CheckAttribute(grid35, """<TextBlock Text="{tx:Bind Has|}" />""", "HasChanges", "HasStatus", "Hash");
        foreach (var (markup, member) in new[]
        {
            ("""<DataGrid Rem| />""", "RememberLayout"),
            ("""<DataGrid ShowV| />""", "ShowValidation"),
            (lookupProbe.Replace("Loo|", "Sor|"), "Sort"),
            (lookupProbe.Replace("Loo|", "Sea|"), "Searchable"),
            (lookupProbe.Replace("Loo|", "Fil|"), "Filter")
        })
        {
            await CheckAttribute(grid34, markup, member);
            await CheckAttribute(compact, markup);
        }
        const string gridLookup = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Lookup="{Bind Rows}" SelectedValuePath="LabelCode" DisplayMemberPath="LabelText"/></DataGrid>""";
        await CheckFormHover(compact, editableColumn, "Editable", "string, number or Boolean");
        await CheckFormHover(grid34, editableColumn, "Editable", "enums, dates and times");
        await CheckFormHover(grid34, gridLookup, "Lookup", "{Bind Departments}");
        foreach (var pathProbe in new[] { gridLookup.Replace("LabelText", "La|"), gridLookup.Replace("SelectedValuePath=\"LabelCode\"", "SelectedValuePath=\"La|\"") })
        {
            await CheckAttribute(grid34, pathProbe, "LabelCode", "LabelText");
            await CheckAttribute(compact, pathProbe);
        }
        var choicesProbe = gridLookup.Replace("Lookup=\"{Bind Rows}\"", "Lookup=\"{Bind Ro|}\"");
        await CheckAttribute(grid34, choicesProbe, "Rows");
        await CheckAttribute(compact, choicesProbe);
        var filterProbe = lookupProbe.Replace("Loo|", "Filter='{Bind Disp|}'");
        await CheckAttribute(grid34, filterProbe, "DisplayText", "DisplayTitle");
        await CheckAttribute(compact, filterProbe);
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("Column DisplayMemberPath=\"", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("tx:Column SelectedValuePath=\"Draft.", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("ComboBox DisplayMemberPath=\"", true),
            "Only compact column paths should trigger typed lookup completion.");

        // Verify 3.4 grid/column hover, live-query interaction, mutual exclusions, temporal Format+Editable gating,
        // compact quick-fixes, typo repairs, navigation, rename, and expression coloring.
        const string grid34Full = """<DataGrid ItemsSource="{Bind Rows}" Virtualize="True" Search="{Bind Name}" RememberLayout="Checkout.Loans" ShowValidation="True" LiveSorting="True" LiveFiltering="True"><Column Bind="LabelText" Searchable="True" Sort="Ascending" Filter="{Bind Name}" Editable="True"/><Column Bind="LabelCode" Lookup="{Bind Rows}" SelectedValuePath="LabelCode" DisplayMemberPath="LabelText"/></DataGrid>""";
        await CheckFormHover(grid34, grid34Full, "RememberLayout", "tx:DataGrid.RememberLayout");
        await CheckFormHover(compact, grid34Full, "RememberLayout", null);
        await CheckFormHover(grid34, """<DataGrid tx:DataGrid.RememberLayout="Checkout.Loans"/>""", "tx:DataGrid.RememberLayout", "tx:DataGrid.RememberLayout");
        await CheckFormHover(compact, """<DataGrid tx:DataGrid.RememberLayout="Checkout.Loans"/>""", "tx:DataGrid.RememberLayout", null);
        await CheckFormHover(grid34, grid34Full, "ShowValidation", "tx:DataGrid.ShowValidation");
        await CheckFormHover(compact, grid34Full, "ShowValidation", null);
        await CheckFormHover(grid34, """<DataGrid tx:DataGrid.ShowValidation="True"/>""", "tx:DataGrid.ShowValidation", "tx:DataGrid.ShowValidation");
        await CheckFormHover(compact, """<DataGrid tx:DataGrid.ShowValidation="True"/>""", "tx:DataGrid.ShowValidation", null);
        await CheckFormHover(grid34, grid34Full, "Virtualize", "tx:Items.Virtualize");
        await CheckFormHover(compact, """<DataGrid tx:Items.Virtualize="True"/>""", "tx:Items.Virtualize", "tx:Items.Virtualize");
        await CheckFormHover(grid34, """<DataGrid ItemsSource="{Bind Rows}" Search="{Bind Name}"/>""", "Search", "Searchable on columns");
        await CheckFormHover(grid34, """<DataGrid ItemsSource="{Bind Rows}" tx:Items.Search="{Bind Name}"/>""", "tx:Items.Search", "Searchable on columns");
        await CheckFormHover(compact, """<DataGrid ItemsSource="{Bind Rows}" SearchMembers="LabelText" Search="{Bind Name}"/>""", "Search", "Specify SearchMembers");
        await CheckFormHover(grid34, grid34Full, "Sort", "Column.Sort");
        await CheckFormHover(compact, grid34Full, "Sort", null);
        await CheckFormHover(grid34, grid34Full, "Searchable", "Column.Searchable");
        await CheckFormHover(compact, grid34Full, "Searchable", null);
        await CheckFormHover(grid34, grid34Full, "Filter", "Column.Filter");
        await CheckFormHover(compact, grid34Full, "Filter", null);
        await CheckFormHover(grid34, grid34Full, "DisplayMemberPath", "Column.DisplayMemberPath");
        await CheckFormHover(grid34, grid34Full, "SelectedValuePath", "Column.SelectedValuePath");
        await CheckFormHover(grid34, grid34Full, "LiveSorting", "Sort on a column");
        await CheckFormHover(grid34, grid34Full, "LiveFiltering", "Filter on a column");
        const string colSortOnly = """<DataGrid ItemsSource="{Bind Rows}" LiveSorting="True"><Column Bind="LabelCode" Sort="Ascending"/></DataGrid>""";
        const string colFilterOnly = """<DataGrid ItemsSource="{Bind Rows}" LiveFiltering="True"><DataGrid.Columns><tx:Column Bind="LabelCode" Filter="{Bind Name}"/></DataGrid.Columns></DataGrid>""";
        await CheckAttribute(grid34, colSortOnly.Replace("LiveSorting=\"True\"", "Liv|"), "LiveSorting");
        await CheckAttribute(compact, colSortOnly.Replace("LiveSorting=\"True\"", "Liv|"));
        await CheckFormHover(grid34, colSortOnly, "LiveSorting", "Sort on a column");
        await CheckFormHover(compact, colSortOnly, "LiveSorting", null);
        await CheckAttribute(grid34, colFilterOnly.Replace("LiveFiltering=\"True\"", "Liv|"), "LiveFiltering");
        await CheckAttribute(compact, colFilterOnly.Replace("LiveFiltering=\"True\"", "Liv|"));
        await CheckFormHover(grid34, colFilterOnly, "LiveFiltering", "Filter on a column");
        await CheckFormHover(compact, colFilterOnly, "LiveFiltering", null);
        await CheckAttribute(grid34, """<DataGrid ItemsSource="{Bind Rows}" Sor|><Column Bind="LabelCode" Sort="Ascending"/></DataGrid>""");
        await CheckAttribute(grid34, """<DataGrid ItemsSource="{Bind Rows}" Sea|><Column Bind="LabelCode" Searchable="True"/></DataGrid>""", "Search");
        await CheckAttribute(grid34, """<DataGrid ItemsSource="{Bind Rows}" Sea|><Column Bind="LabelCode" Searchable="False"/></DataGrid>""", "Search", "SearchMembers");

        var temporalModel = ModelSource.Replace("public bool CanReturn => true;",
            "public bool CanReturn => true; public System.DateTime Due { get; set; } public RecordStatus RowStatus { get; set; } public ViewModel Draft { get; }");
        var grid34Temporal = grid34.Solution.WithDocumentText(sourceId, SourceText.From(temporalModel)).GetProject(projectId)!;
        var compactTemporal = compact.Solution.WithDocumentText(sourceId, SourceText.From(temporalModel)).GetProject(projectId)!;
        await CheckColumnValuesAsync();
        async Task CheckColumnValuesAsync()
        {
            var model = temporalModel.Replace("public bool CanReturn => true;",
                "public bool CanReturn => true; public decimal? Quantity { get; set; } public decimal Total => 0m; public object Detail { get; set; }")
                .Replace("public bool CanEdit => true;",
                    "public bool CanEdit => true; public int? Count { get; set; } public object Detail { get; set; } public ViewModel[] People { get; }");
            var current = solution.WithDocumentText(sourceId, SourceText.From(model))
                .WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage",
                    implicitProperties: true, implicitExtensions: true, grid35: true))).GetProject(projectId)!;
            var previous = grid34.Solution.WithDocumentText(sourceId, SourceText.From(model)).GetProject(projectId)!;
            const string editableAmount = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Quantity" Editable="True" For| /></DataGrid>""";
            const string formattedAmount = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Quantity" Format="N2" Edi| /></DataGrid>""";
            const string both = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Quantity" Editable="True" Format="N2"/></DataGrid>""";
            var formattedPath = both.Replace("Quantity", "|");
            await CheckAttribute(current, formattedPath, "Due", "Quantity");
            await CheckAttribute(previous, formattedPath, "Due");
            await CheckAttribute(compactTemporal, formattedPath);
            var nestedPath = formattedPath.Replace("Editable=\"True\"", "IsReadOnly=\"False\"").Replace("|", "Draft.|");
            await CheckAttribute(current, nestedPath, "Count");
            await CheckAttribute(previous, nestedPath);
            await CheckAttribute(current, formattedPath.Replace("|", "Dra|.Count"), "Draft");
            foreach (var property in new[] { "Quantity", "Draft.Count" })
            {
                await CheckAttribute(current, editableAmount.Replace("Quantity", property), "Format");
                await CheckAttribute(current, formattedAmount.Replace("Quantity", property), "Editable");
                await CheckAttribute(previous, editableAmount.Replace("Quantity", property));
                await CheckAttribute(previous, formattedAmount.Replace("Quantity", property));
            }
            var writable = editableAmount.Replace("Editable=\"True\"", "IsReadOnly=\"False\"");
            await CheckAttribute(current, writable, "Format");
            await CheckAttribute(previous, writable);
            await CheckAttribute(previous, editableAmount.Replace("True", "False"), "Format");
            await CheckAttribute(current, editableAmount.Replace("Quantity", "LabelText"));
            await CheckAttribute(current, formattedAmount.Replace("Quantity", "RowStatus"));
            await CheckAttribute(current, formattedAmount.Replace("Quantity", "Total"));
            await CheckFormHover(current, both, "Format", "editable numbers");
            await CheckFormHover(current, both, "Editable", "Format on numbers");
            await CheckFormHover(previous, both, "Format", null);
            await CheckFormHover(previous, both, "Editable", null);
            var currentHelp = XamlFormProperties.ColumnDescriptions(new[] { current });
            var sharedHelp = XamlFormProperties.ColumnDescriptions(new[] { current, previous });
            Require(currentHelp("Format")?.Contains("editable numbers") == true &&
                currentHelp("Editable")?.Contains("Format on numbers") == true &&
                sharedHelp("Format")?.Contains("editable dates and times") == true &&
                sharedHelp("Editable")?.Contains("Format on numbers") == false,
                "Column completion descriptions must respect the capabilities of all linked projects.");
            const string summary = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Quantity" Summary="|"/></DataGrid>""";
            var numeric = new[] { "Average", "Avg", "Count", "Max", "Min", "Sum" };
            await CheckAttribute(current, summary, numeric);
            await CheckAttribute(current, summary.Replace("Quantity", "Draft.Count"), numeric);
            await CheckAttribute(current, summary.Replace("Quantity", "UnfinishedPath"), numeric);
            foreach (var property in new[] { "Due", "LabelText", "RowStatus", "Draft.Name" })
                await CheckAttribute(current, summary.Replace("Quantity", property), "Count", "Max", "Min");
            await CheckAttribute(current, summary.Replace("Quantity", "Detail"), "Count");
            await CheckAttribute(current, summary.Replace("|", "av|"), "Average", "Avg");
            await CheckAttribute(current, summary.Replace("|", "sum|").Replace("Quantity", "Due"));
            await CheckAttribute(current, summary.Replace("Summary=", "HeaderTemplate='{StaticResource Header}' Summary="));
            await CheckAttribute(current, summary.Replace("<Column", "<local:Column"));
            await CheckAttribute(grid34Temporal, summary.Replace("Quantity", "Due"));
            await CheckAttribute(grid35, """<DataGrid ItemsSource="{tx:Bind Rows}"><DataGrid.Columns><tx:Column Summary='m|' Bind='LabelText'/></DataGrid.Columns></DataGrid>""", "Max", "Min");
            await CheckAttribute(current, summary.Replace("Summary=\"|\"", "Sum|"), "Summary");
            await CheckFormHover(current, summary.Replace("|", "Sum"), "Summary", "Column.Summary");
            await CheckFormHover(grid34Temporal, summary.Replace("Quantity", "Due").Replace("|", "Max"), "Summary", null);

            var grid37 = current.Solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
                CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, implicitExtensions: true,
                    grid35: true, grid37: true))).GetProject(projectId)!;
            var calculated = summary.Replace("Quantity", "{= Quantity * 2}");
            await CheckAttribute(grid37, calculated, numeric);
            await CheckAttribute(current, calculated);
            await CheckAttribute(grid37, calculated.Replace("Quantity * 2", "Quantity > 0"), "Count");
            await CheckFormHover(grid37, calculated.Replace("|", "Sum"), "Summary", "unrounded");
            const string customer = """<DataGrid ItemsSource="{Bind Rows}" Search="{Bind Name}"><Column Bind="Draft.Name" Sear| /></DataGrid>""";
            await CheckAttribute(grid37, customer, "Searchable");
            await CheckAttribute(current, customer);
            await CheckAttribute(grid37, customer.Replace("Sear|", "Fil|"), "Filter");
            await CheckAttribute(current, customer.Replace("Sear|", "Fil|"));
            var supplier = gridLookup.Replace("/>", " Sear| />")
                .Replace("<DataGrid ", """<DataGrid Search="{Bind Name}" """);
            await CheckAttribute(grid37, supplier, "Searchable");
            await CheckAttribute(current, supplier);
            await CheckFormHover(grid37, supplier.Replace("Sear|", "Searchable='True'"), "Searchable", "displayed text");
            Require(XamlFormProperties.ColumnDescriptions(new[] { grid37 })("Filter")?.Contains("nested path") == true &&
                XamlFormProperties.ColumnDescriptions(new[] { grid37, current })("Filter")?.Contains("nested path") == false,
                "A linked 3.5 consumer must suppress descriptions that require 3.7.");

            var grid38 = current.Solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
                CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, implicitExtensions: true,
                    grid35: true, grid37: true, grid38: true))).GetProject(projectId)!;
            const string headers = """<DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True"><Column Bind="LabelText"/></DataGrid>""";
            await CheckAttribute(grid38, headers.Replace("FilterHeaders=\"True\"", "FilterH|"), "FilterHeaders");
            await CheckAttribute(grid37, headers.Replace("FilterHeaders=\"True\"", "FilterH|"));
            await CheckAttribute(grid38, headers.Replace("<DataGrid ", "<DataGrid Def| "), "DeferFilterRefresh");
            await CheckAttribute(grid38, customer.Replace("Sear|", "Fil|"), "Filter", "FilterHeader");
            await CheckAttribute(grid38, customer.Replace("Sear|", "FilterHeader='True' Fil|"));
            await CheckAttribute(grid38, customer.Replace("Sear|", "Filter='{Bind Name}' FilterH|"));
            await CheckAttribute(grid38, supplier.Replace("Sear|", "FilterH|"));
            await CheckFormHover(grid38, headers, "FilterHeaders", "Boolean");
            await CheckFormHover(grid37, headers, "FilterHeaders", null);
            await CheckFormHover(grid38, customer.Replace("Sear|", "FilterHeader='True'"), "FilterHeader", "view-model");
            Require(XamlFormProperties.ColumnDescriptions(new[] { grid38 })("FilterHeader") != null &&
                XamlFormProperties.ColumnDescriptions(new[] { grid38, grid37 })("FilterHeader") == null,
                "A linked 3.7 consumer must suppress the 3.8 header filter description.");

            var grid39 = current.Solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
                CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true, implicitExtensions: true,
                    grid35: true, grid37: true, grid38: true, grid39: true))).GetProject(projectId)!;
            var delay = headers.Replace("<DataGrid ", "<DataGrid FilterHeaderD| ");
            await CheckAttribute(grid39, delay, "FilterHeaderDelay");
            await CheckAttribute(grid38, delay);
            await CheckAttribute(grid39, delay.Replace("FilterHeaders=", "tx:DataGrid.FilterHeaders="), "FilterHeaderDelay");
            await CheckAttribute(grid39, delay.Replace("FilterHeaders=\"True\"", "").Replace("/>", " FilterHeader='True'/>"), "FilterHeaderDelay");
            await CheckAttribute(grid39, delay.Replace("LabelText", "CanReturn"));
            await CheckAttribute(grid39, delay.Replace("/>", " Filter='{Bind Name}'/><Column Bind='CanReturn'/>"));
            await CheckAttribute(grid39, delay.Replace("FilterHeaders=\"True\"", ""));
            await CheckAttribute(grid39, delay.Replace("{Bind Rows}", "{Binding Rows}"));
            await CheckAttribute(grid39, delay.Replace("FilterHeaderD|", "FilterHeaderDelay='150' FilterHeaderD|"));
            await CheckAttribute(grid39, delay.Replace("FilterHeaderD|", "tx:DataGrid.FilterHeaderDelay='150' FilterHeaderD|"));
            await CheckAttribute(grid39, "<StackPanel>" + headers + delay.Replace("LabelText", "CanReturn") + "</StackPanel>");
            var delayed = delay.Replace("FilterHeaderD|", "FilterHeaderDelay='150'");
            await CheckFormHover(grid39, delayed, "FilterHeaderDelay", "milliseconds");
            await CheckFormHover(grid39, delayed.Replace("FilterHeaderDelay", "tx:DataGrid.FilterHeaderDelay"),
                "tx:DataGrid.FilterHeaderDelay", "milliseconds");
            await CheckFormHover(grid38, delayed, "FilterHeaderDelay", null);
            await CheckGrid39Async(grid39, grid38, model);

            // A 3.5 filter in a shared view must not suppress a later 3.4 completion.
            await CheckAttribute(previous, """
                <DataGrid ItemsSource="{Bind Rows}">
                    <Column Bind="RowStatus" Filter="{Bind Status}"/>
                    <Column Bind="LabelText" Filter="{Bind Disp|}"/>
                </DataGrid>
                """, "DisplayText", "DisplayTitle");
            await CheckAttribute(previous, """
                <DataGrid ItemsSource="{Bind Rows}">
                    <Column Bind="LabelCode" Lookup="{Bind Rows}" SelectedValuePath="LabelCode" Filter="{Bind Name}"/>
                    <Column Bind="Due" Sort="Des|"/>
                </DataGrid>
                """, "Desc", "Descending");

            // A mistyped filter in another column should not hide valid sort options.
            await CheckAttribute(current, """
                <DataGrid ItemsSource="{Bind Rows}">
                    <Column Bind="RowStatus" Filter="{Bind Name}"/>
                    <Column Bind="Due" Sort="Des|"/>
                </DataGrid>
                """, "Desc", "Descending");

            const string sort = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Draft.Name" Sort="|"/></DataGrid>""";
            await CheckAttribute(grid34Temporal, sort, "Asc", "Ascending", "Desc", "Descending");
            await CheckAttribute(current, sort.Replace("|", "de|"), "Desc", "Descending");
            await CheckAttribute(grid35, """<DataGrid ItemsSource="{tx:Bind Rows}"><tx:Column Sort = 'asce|' Bind="LabelText"/></DataGrid>""", "Ascending");
            await CheckAttribute(current, sort.Replace("Draft.Name", "Detail"));
            await CheckAttribute(current, sort.Replace("<DataGrid ", "<DataGrid SortBy='LabelText' "));
            await CheckAttribute(current, sort.Replace("<Column", "<local:Column"));
            var sortAttribute = sort.Replace("Sort=\"|\"", "Sor| ");
            await CheckAttribute(current, sortAttribute, "Sort");
            await CheckAttribute(current, sortAttribute.Replace("Draft.Name", "Draft.Detail"));
            await CheckAttribute(current, sortAttribute.Replace("<DataGrid ", "<DataGrid SortBy='LabelText' "));
            const string existingSort = """<Column Bind="LabelText" Sort="Ascending" />""";
            foreach (var probe in new[] { sort, sortAttribute })
            {
                var duplicate = probe.Replace("Draft.Name", "LabelText");
                await CheckAttribute(current, duplicate.Replace("</DataGrid>", existingSort + "</DataGrid>"));
                await CheckAttribute(current, duplicate.Replace("<Column", existingSort + "<Column"));
                const string lookupSort = """<Column Bind="Draft" Lookup="{Bind People}" DisplayMemberPath="Name" IsReadOnly="True" Sort="Ascending" />""";
                await CheckAttribute(current, probe.Replace("</DataGrid>", lookupSort + "</DataGrid>"));
            }
            await CheckAttribute(current, sort.Replace("</DataGrid>", existingSort + "</DataGrid>"),
                "Asc", "Ascending", "Desc", "Descending");
            await CheckAttribute(compactTemporal, sort);
            Require(XamlBindingMemberCompletionProvider.InTypedAttribute("tx:Column Sort = '", true) &&
                XamlBindingMemberCompletionProvider.InTypedAttribute("Column Summary=\"", true) &&
                !XamlBindingMemberCompletionProvider.InTypedAttribute("DataGrid Sort=\"", true) &&
                !XamlBindingMemberCompletionProvider.InTypedAttribute("Column local:Sort=\"", true),
                "Column value lists must appear on opening quotes without taking over unrelated attributes.");
        }

        async Task CheckGrid39Async(Project grid39, Project grid38, string model)
        {
            Require(XamlBindingMemberCompletionProvider.InTypedAttribute("DataGrid SearchMode='", true) &&
                XamlBindingMemberCompletionProvider.InTypedAttribute("DataGrid tx:DataGrid.SearchMode='", true) &&
                !XamlBindingMemberCompletionProvider.InTypedAttribute("ListBox SearchMode='", true) &&
                XamlBindingMemberCompletionProvider.TryGetTrigger("DataGrid ui:GridPaste.", true, out var attached) && attached,
                "Grid completion should trigger when the user starts a search mode or a GridPaste member.");
            const string search = """<DataGrid ItemsSource="{Bind Rows}" Search="{Bind Name}" SearchMembers="LabelText" SearchMo| />""";
            await CheckAttribute(grid39, search, "SearchMode");
            await CheckAttribute(grid38, search);
            await CheckAttribute(grid39, search.Replace("Search=", "tx:Items.Search="), "SearchMode");
            await CheckAttribute(grid39, search.Replace("Search=\"{Bind Name}\"", ""));
            await CheckAttribute(grid39, search.Replace("{Bind Rows}", "{Binding Rows}"));
            await CheckAttribute(grid39, search.Replace("{Bind Name}", "{Binding Name}"));
            await CheckAttribute(grid39, search.Replace("Search=", "tx:Items.Search=").Replace("{Bind Name}", "{Binding Name}"));
            await CheckAttribute(grid39, search.Replace("DataGrid", "ListBox"));
            await CheckAttribute(grid39, search.Replace("SearchMo|", "tx:DataGrid.SearchMode='Find' SearchMo|"));
            var mode = search.Replace("SearchMo|", "SearchMode='|'");
            await CheckAttribute(grid39, mode, "Filter", "Find");
            await CheckAttribute(grid39, mode.Replace("|", "fin|"), "Find");
            await CheckAttribute(grid39, mode.Replace("SearchMode=", "tx:DataGrid.SearchMode="), "Filter", "Find");
            await CheckAttribute(grid39, mode.Replace("SearchMode=", "local:DataGrid.SearchMode="));
            await CheckAttribute(grid39, mode.Replace("Search=\"{Bind Name}\"", ""));
            await CheckAttribute(grid38, mode);
            var find = mode.Replace("|", "Find");
            await CheckFormHover(grid39, find, "SearchMode", "Shift+F3");
            await CheckFormHover(grid39, find.Replace("Search=", "tx:Items.Search="), "tx:Items.Search", "without hiding");
            await CheckFormHover(grid39, find.Replace("SearchMode=", "tx:DataGrid.SearchMode="), "tx:DataGrid.SearchMode", "Filter (default)");
            await CheckFormHover(grid38, find, "SearchMode", null);
            var explicitGrid = grid39.Solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(
                CreateConfig(path, itemGroup: "WxsgNativePage", grid35: true, grid37: true, grid38: true, grid39: true))).GetProject(projectId)!;
            var qualifiedMode = mode.Replace("{Bind ", "{tx:Bind ").Replace("Search=", "tx:Items.Search=")
                .Replace("SearchMode=", "tx:DataGrid.SearchMode=").Replace("SearchMembers=", "tx:Items.SearchMembers=");
            await CheckAttribute(explicitGrid, qualifiedMode, "Filter", "Find");
            await CheckAttribute(explicitGrid, mode);
            await CheckAttribute(grid39, find.Replace("/>", "LiveF| />"));
            await CheckAttribute(grid39, find.Replace("/>", "Def| />"));
            await CheckAttribute(grid39, find.Replace("/>", "Filter='CanReturn' LiveF| />"), "LiveFiltering");
            await CheckAttribute(grid39, find.Replace("Find", "Filter").Replace("/>", "Def| />"), "DeferFilterRefresh");

            const string range = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Draft.Count" Fil| /></DataGrid>""";
            await CheckAttribute(grid39, range, "Filter", "FilterMax", "FilterMin");
            await CheckAttribute(grid38, range, "Filter");
            await CheckAttribute(grid39, range.Replace("Draft.Count", "Quantity"), "Filter", "FilterMax", "FilterMin");
            await CheckAttribute(grid39, range.Replace("Draft.Count", "Total"), "Filter", "FilterMax", "FilterMin");
            // A source-defined lookalike has no DateOnly comparison contract.
            var dateModel = model.Replace("public bool CanReturn", "public System.DateOnly? Date { get; set; } public bool CanReturn") +
                " namespace System { public struct DateOnly { } }";
            var lookalike = grid39.Solution.WithDocumentText(sourceId, SourceText.From(dateModel)).GetProject(projectId)!;
            await CheckAttribute(lookalike, range.Replace("Draft.Count", "Date").Replace("Fil|", "FilterM|"));
            foreach (var pathName in new[] { "LabelText", "Due", "RowStatus", "CanReturn", "Detail", "{= Total * 2}" })
                await CheckAttribute(grid39, range.Replace("Draft.Count", pathName).Replace("Fil|", "FilterM|"));
            await CheckAttribute(grid39, range.Replace("Fil|", "Lookup='{Bind Rows}' FilterM|"));
            await CheckAttribute(grid39, range.Replace("Fil|", "Filter='{Bind Count}' FilterM|"));
            await CheckAttribute(grid39, range.Replace("Fil|", "FilterHeader='True' FilterM|"));
            var minimum = range.Replace("Fil|", "FilterMin='{Bind Count}'");
            await CheckAttribute(grid39, minimum.Replace("/>", "Fil| />"), "FilterMax");
            await CheckAttribute(grid39, minimum.Replace("/>", "Loo| />"));
            await CheckAttribute(grid39, minimum.Replace("Count}'", "Cou|}'"), "Count");
            await CheckAttribute(grid38, minimum.Replace("Count}'", "Cou|}'"));
            var qualifiedMaximum = minimum.Replace("FilterMin", "FilterMax").Replace("{Bind ", "{tx:Bind ")
                .Replace("<Column ", "<tx:Column ").Replace("Count}'", "Cou|}'");
            await CheckAttribute(explicitGrid, qualifiedMaximum, "Count");
            await CheckAttribute(grid38, qualifiedMaximum);
            await CheckAttribute(grid39, minimum.Replace("<DataGrid ", "<DataGrid Def| "), "DeferFilterRefresh");
            await CheckAttribute(grid39, minimum.Replace("Min=", "Max=").Replace("<DataGrid ", "<DataGrid LiveF| "), "LiveFiltering");
            await CheckFormHover(grid39, minimum, "FilterMin", "inclusive minimum");
            await CheckFormHover(grid39, minimum.Replace("Min=", "Max="), "FilterMax", "inclusive maximum");
            await CheckFormHover(grid38, minimum, "FilterMin", null);
            var rangePage = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", minimum);
            var rangeValue = rangePage.LastIndexOf("Count", StringComparison.Ordinal);
            Require(await XamlBindingNavigation.FindDefinitionAsync(new[] { grid39 }, new[] { projectPath }, path,
                    rangePage, new TextSpan(rangeValue, 0), token) is { } bound && bound.Text.ToString(bound.Span) == "Count" &&
                await XamlBindingNavigation.FindDefinitionAsync(new[] { grid38 }, new[] { projectPath }, path,
                    rangePage, new TextSpan(rangeValue, 0), token) is null,
                "Range navigation must honor the project's grid version.");
            Require(XamlFormProperties.ColumnDescriptions(new[] { grid39 })("FilterMin")?.Contains("DateOnly") == true &&
                XamlFormProperties.ColumnDescriptions(new[] { grid39, grid38 })("FilterMax") == null,
                "Range help must be available in every linked project.");

            var paste = "<DataGrid " + importControls + " ui:GridPaste.Handler='{Binding Paste}' ui:GridPaste.Fi| />";
            var fill = paste.Replace("Fi|", "FillDown='True'");
            var pasteAssembly = controlsAssembly.AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                namespace TypedXaml.Wpf.Controls
                {
                    public static class GridPaste
                    {
                        public static void SetFillDown(System.Windows.Controls.DataGrid grid, bool value) { }
                    }
                }
                """));
            using var pasteImage = new MemoryStream();
            var emitted = pasteAssembly.Emit(pasteImage, cancellationToken: token);
            Require(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            var controls39 = MetadataReference.CreateFromImage(pasteImage.ToArray());
            var paste39 = grid39.AddMetadataReference(controls39);
            var olderControls = grid39.AddMetadataReference(MetadataReference.CreateFromImage(controlsImage.ToArray()));
            await CheckAttribute(paste39, paste, "FillDown");
            await CheckAttribute(paste39, paste.Replace("ui:GridPaste.Fi|", "ui:GridPaste.|"), "FillDown");
            await CheckAttribute(paste39, paste.Replace("ui:GridPaste.Fi|", "ui:GridPaste.Fi|llDown='True'"), "FillDown");
            await CheckAttribute(paste39, paste.Replace("DataGrid", "ListBox"));
            await CheckAttribute(paste39, paste.Replace("ui:GridPaste.Handler='{Binding Paste}'", ""));
            await CheckAttribute(paste39, paste.Replace("ui:GridPaste.Fi|", "local:GridPaste.Fi|"));
            await CheckAttribute(paste39, fill.Replace("/>", "ui:GridPaste.Fi| />"));
            await CheckAttribute(olderControls, paste);
            await CheckAttribute(grid38.AddMetadataReference(controls39), paste);
            await CheckFormHover(paste39, fill, "ui:GridPaste.FillDown", "Ctrl+D");
            await CheckFormHover(olderControls, fill, "ui:GridPaste.FillDown", null);
            await CheckFormHover(grid38.AddMetadataReference(controls39), fill, "ui:GridPaste.FillDown", null);
        }

        const string dueFormatted = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Due" Format="yyyy-MM-dd" Edi| /></DataGrid>""";
        const string dueEditable = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Due" Editable="True" For| /></DataGrid>""";
        const string dueBoth = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="Due" Format="yyyy-MM-dd" Editable="True"/></DataGrid>""";
        await CheckAttribute(grid34Temporal, dueFormatted, "Editable");
        await CheckAttribute(compactTemporal, dueFormatted);
        await CheckAttribute(grid34Temporal, dueEditable, "Format");
        await CheckAttribute(compactTemporal, dueEditable);
        await CheckFormHover(grid34Temporal, dueBoth, "Format", "The editor uses the underlying value.");
        await CheckFormHover(compactTemporal, dueBoth, "Format", null);
        await CheckFormHover(grid34Temporal, dueBoth, "Editable", "enums, dates and times");
        await CheckFormHover(compactTemporal, dueBoth, "Editable", null);

        // Verify 3.5 Column.ClipboardContentBinding hover, completion, navigation, rename, and typed Column.Filter support.
        var grid35Temporal = solution.WithDocumentText(sourceId, SourceText.From(temporalModel))
            .WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage",
                implicitProperties: true, implicitExtensions: true, grid35: true))).GetProject(projectId)!;
        const string clipboardAttrProbe = """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Cli| /></DataGrid>""";
        await CheckAttribute(grid35Temporal, clipboardAttrProbe, "ClipboardContentBinding");
        await CheckAttribute(grid34Temporal, clipboardAttrProbe);
        await CheckAttribute(compactTemporal, clipboardAttrProbe);
        await CheckAttribute(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{Bind LabelText}" Cli| /></DataGrid>""");
        await CheckAttribute(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><local:Column Bind="LabelCode" Cli| /></DataGrid>""");
        await CheckAttribute(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{Bind |}" /></DataGrid>""",
            "CanReturn", "Draft", "Due", "LabelCode", "LabelText", "RowStatus");
        await CheckAttribute(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{Bind La|}" /></DataGrid>""",
            "LabelCode", "LabelText");
        await CheckAttribute(grid34Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{Bind La|}" /></DataGrid>""");
        await CheckAttribute(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{Bind Draft.Na|}" /></DataGrid>""",
            "Name");
        await CheckAttribute(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{tx:Bind La|}" /></DataGrid>""",
            "LabelCode", "LabelText");
        await CheckAttribute(grid35Temporal, """<DataGrid ItemsSource="{tx:Bind Rows}"><DataGrid.Columns><tx:Column Bind="LabelCode" ClipboardContentBinding="{tx:Bind La|}" /></DataGrid.Columns></DataGrid>""",
            "LabelCode", "LabelText");
        const string clipboardColumn = """<DataGrid ItemsSource="{Bind Rows}"><Column Header="Code" Bind="LabelCode" Format="G" ClipboardContentBinding="{Bind LabelText}"/></DataGrid>""";
        await CheckFormHover(grid35Temporal, clipboardColumn, "ClipboardContentBinding", "Bound lookups copy the displayed label.");
        await CheckFormHover(grid34Temporal, clipboardColumn, "ClipboardContentBinding", null);
        await CheckFormHover(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column AutoHeader="True" Bind="LabelCode" Lookup="{Bind Rows}" SelectedValuePath="LabelCode" DisplayMemberPath="LabelText" ClipboardContentBinding="{Binding LabelText}"/></DataGrid>""",
            "ClipboardContentBinding", "Column.ClipboardContentBinding");
        await CheckFormHover(grid35Temporal, """<DataGrid ItemsSource="{tx:Bind Rows}"><DataGrid.Columns><tx:Column Bind="LabelCode" ClipboardContentBinding="{tx:Bind LabelText}"/></DataGrid.Columns></DataGrid>""",
            "ClipboardContentBinding", "Column.ClipboardContentBinding");
        await CheckFormHover(grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><DataGrid.Columns><DataGridTextColumn Binding="{Bind LabelCode}" ClipboardContentBinding="{Bind LabelText}"/></DataGrid.Columns></DataGrid>""",
            "ClipboardContentBinding", null);

        var clipboardPage = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", clipboardColumn);
        var clipPropPos = clipboardPage.IndexOf("ClipboardContentBinding=\"{Bind LabelText}\"", StringComparison.Ordinal) + "ClipboardContentBinding=\"{Bind ".Length;
        var clipDef = await XamlBindingNavigation.FindDefinitionAsync(new[] { grid35Temporal }, new[] { projectPath },
            path, clipboardPage, new TextSpan(clipPropPos + 1, 0), token);
        var clipTip = await XamlPropertyQuickInfoProvider.FindAsync(new[] { grid35Temporal }, new[] { projectPath },
            path, clipboardPage, clipPropPos + 1, token);
        Require(clipDef is not null && clipDef.Text.ToString(clipDef.Span) == "LabelText" &&
            clipTip is { } clipHover && clipHover.Span == new TextSpan(clipPropPos, "LabelText".Length) &&
            clipHover.Content.Contains("CheckoutRow.LabelText"),
            "Expected definition and hover inside Column.ClipboardContentBinding, got " + clipTip?.Content);
        var clipColors = await XamlExpressionColors.FindAsync(new[] { grid35Temporal }, new[] { projectPath },
            path, SourceText.From(clipboardPage), token);
        Require(clipColors.Any(c => clipboardPage.Substring(c.Span.Start, c.Span.Length) == "LabelText"),
            "Column.ClipboardContentBinding {Bind ...} should be expression-colored.");

        // Typed Column.Filter hover & completion on enum, Boolean, scalar, and key-backed lookup columns.
        await CheckFormHover(grid34Temporal, grid34Full, "Filter", "direct text column");
        await CheckFormHover(grid35Temporal, grid34Full, "Filter", "enum, Boolean, scalar, or key-backed lookup");
        foreach (var (columnAttrs, filterPrefix, expectedVm) in new[]
        {
            ("""Bind="RowStatus" """, "Sta|", new[] { "Status" }),
            ("""Bind="CanReturn" """, "Can|", new[] { "CanEdit" }),
            ("""Bind="Due" """, "Disp|", Array.Empty<string>()),
            ("""Bind="LabelCode" Lookup="{Bind Rows}" SelectedValuePath="LabelCode" DisplayMemberPath="LabelText" """, "Disp|", new[] { "DisplayText", "DisplayTitle" })
        })
        {
            var attrProbe = $$"""<DataGrid ItemsSource="{Bind Rows}"><Column {{columnAttrs}}Fil| /></DataGrid>""";
            await CheckAttribute(grid35Temporal, attrProbe, "Filter");
            await CheckAttribute(grid34Temporal, attrProbe);
            await CheckAttribute(compactTemporal, attrProbe);
            var valueProbe = $$"""<DataGrid ItemsSource="{Bind Rows}"><Column {{columnAttrs}}Filter="{Bind {{filterPrefix}}}" /></DataGrid>""";
            await CheckAttribute(grid35Temporal, valueProbe, expectedVm);
            await CheckAttribute(grid34Temporal, valueProbe);
            await CheckAttribute(compactTemporal, valueProbe);
            var filterHoverMarkup = $$"""<DataGrid ItemsSource="{Bind Rows}"><Column {{columnAttrs}}Filter="{Bind Name}" /></DataGrid>""";
            await CheckFormHover(grid35Temporal, filterHoverMarkup, "Filter", "enum, Boolean, scalar, or key-backed lookup");
            await CheckFormHover(grid34Temporal, filterHoverMarkup, "Filter", null);
            await CheckFormHover(compactTemporal, filterHoverMarkup, "Filter", null);
        }

        foreach (var (proj, body, from, to) in new[]
        {
            (grid34, """<DataGrid tx:DataGrid.RememberLayout="Checkout.Loans"/>""", "tx:DataGrid.RememberLayout", (string?)"RememberLayout"),
            (compact, """<DataGrid tx:DataGrid.RememberLayout="Checkout.Loans"/>""", "tx:DataGrid.RememberLayout", null),
            (grid34, """<DataGrid tx:DataGrid.ShowValidation="True"/>""", "tx:DataGrid.ShowValidation", "ShowValidation"),
            (compact, """<DataGrid tx:DataGrid.ShowValidation="True"/>""", "tx:DataGrid.ShowValidation", null),
            (grid34, """<DataGrid tx:Items.Virtualize="True"/>""", "tx:Items.Virtualize", "Virtualize"),
            (grid34, """<DataGrid ItemsSource="{Bind Rows}" tx:Items.Search="{Bind Name}"><Column Bind="LabelCode" Searchable="True"/></DataGrid>""", "tx:Items.Search", "Search"),
            (grid34, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Lookup="{tx:Bind Rows}" SelectedValuePath="LabelCode"/></DataGrid>""", "tx:Bind", "Bind"),
            (grid34, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Filter="{tx:Bind Name}"/></DataGrid>""", "tx:Bind", "Bind"),
            (grid35Temporal, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{tx:Bind LabelText}"/></DataGrid>""", "tx:Bind", "Bind")
        })
        {
            var markup = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", body);
            var pos = markup.LastIndexOf(from, StringComparison.Ordinal);
            var compactFix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { proj },
                new[] { projectPath }, path, markup, new TextSpan(pos + 1, 0), token);
            if (to is null)
                Require(compactFix is null, "Unexpected 3.4 compact fix for " + body);
            else
                Require(compactFix is not null && compactFix.TryApply(markup, out var applied) &&
                    applied == markup.Remove(pos, from.Length).Insert(pos, to),
                    "Expected compact spelling " + from + " -> " + to + " for " + body);
        }

        foreach (var (broken, typo, repairedToken) in new[]
        {
            ("""<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCod" Editable="True"/></DataGrid>""", "LabelCod", "LabelCode"),
            ("""<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" ClipboardContentBinding="{Bind LabelTex}"/></DataGrid>""", "LabelTex", "LabelText"),
            ("""<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Filter="{Bind Naem}"/></DataGrid>""", "Naem", "Name"),
            ("""<DataGrid ItemsSource="{Bind Rows}" Search="{Bind Naem}"><Column Bind="LabelCode" Searchable="True"/></DataGrid>""", "Naem", "Name")
        })
        {
            var markup = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", broken);
            var pos = markup.IndexOf(typo, StringComparison.Ordinal);
            var repairFix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { grid35Temporal },
                new[] { projectPath }, path, markup, new TextSpan(pos + 1, 0), token);
            Require(repairFix is { SuggestedMember: var member } && member == repairedToken &&
                repairFix.TryApply(markup, out var fixedMarkup) && fixedMarkup == markup.Replace(typo, repairedToken),
                "Expected typo repair " + typo + " -> " + repairedToken + " in " + broken);
        }

        var grid34Page = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", grid34Full);
        var grid34Colors = await XamlExpressionColors.FindAsync(new[] { grid34 }, new[] { projectPath },
            path, SourceText.From(grid34Page), token);
        var coloredTexts = grid34Colors.Select(c => grid34Page.Substring(c.Span.Start, c.Span.Length)).ToArray();
        Require(coloredTexts.Count(t => t == "Name") == 2 && coloredTexts.Count(t => t == "Rows") == 2,
            "3.4 Search, Filter and Lookup bindings should be expression-colored: " + string.Join(", ", coloredTexts));

        foreach (var (needle, expectedProp) in new[]
        {
            ("Bind=\"LabelText\"", "LabelText"),
            ("DisplayMemberPath=\"LabelText\"", "LabelText"),
            ("SelectedValuePath=\"LabelCode\"", "LabelCode"),
            ("Lookup=\"{Bind Rows}\"", "Rows"),
            ("Filter=\"{Bind Name}\"", "Name"),
            ("Search=\"{Bind Name}\"", "Name")
        })
        {
            var anchor = grid34Page.IndexOf(needle, StringComparison.Ordinal);
            var pos = grid34Page.IndexOf(expectedProp, anchor, StringComparison.Ordinal);
            var def = await XamlBindingNavigation.FindDefinitionAsync(new[] { grid34 }, new[] { projectPath },
                path, grid34Page, new TextSpan(pos + 1, 0), token);
            var tipInfo = await XamlPropertyQuickInfoProvider.FindAsync(new[] { grid34 }, new[] { projectPath },
                path, grid34Page, pos + 1, token);
            Require(def is not null && def.Text.ToString(def.Span) == expectedProp &&
                tipInfo is { } hoverTip && hoverTip.Span == new TextSpan(pos, expectedProp.Length) &&
                hoverTip.Content.Contains("." + expectedProp),
                "Expected definition and hover for " + needle + ", got " + tipInfo?.Content);
        }

        var labelTextPos = grid34Page.IndexOf("DisplayMemberPath=\"LabelText\"", StringComparison.Ordinal) + "DisplayMemberPath=\"".Length;
        var labelTextDef = await XamlBindingNavigation.FindDefinitionAsync(new[] { grid34 }, new[] { projectPath },
            path, grid34Page, new TextSpan(labelTextPos + 1, 0), token) ?? throw new InvalidOperationException("Missing LabelText def.");
        var labelTextDecl = await XamlBindingNavigation.FindPropertiesAsync(grid34.Solution, labelTextDef.Path, () => labelTextDef.Text, labelTextDef.Span, token);
        var labelTextPlan = await XamlRenamePlan.CreateAsync(labelTextDecl, await XamlBindingNavigation.FindConsumersAsync(labelTextDecl, token),
            new Dictionary<string, SourceText?> { [path] = SourceText.From(grid34Page) }, "DisplayLabel", token);
        Require(labelTextPlan.CanApply &&
            labelTextPlan.Files.Single(f => f.Path == path).After.ToString() == grid34Page.Replace("LabelText", "DisplayLabel"),
            "Renaming a row/lookup display property must update both Bind and DisplayMemberPath. " + labelTextPlan.Preview);

        var searchPos = grid34Page.IndexOf("Filter=\"{Bind Name}\"", StringComparison.Ordinal) + "Filter=\"{Bind ".Length;
        var searchDef = await XamlBindingNavigation.FindDefinitionAsync(new[] { grid34 }, new[] { projectPath },
            path, grid34Page, new TextSpan(searchPos + 1, 0), token) ?? throw new InvalidOperationException("Missing Name def.");
        var searchDecl = await XamlBindingNavigation.FindPropertiesAsync(grid34.Solution, searchDef.Path, () => searchDef.Text, searchDef.Span, token);
        var searchPlan = await XamlRenamePlan.CreateAsync(searchDecl, await XamlBindingNavigation.FindConsumersAsync(searchDecl, token),
            new Dictionary<string, SourceText?> { [path] = SourceText.From(grid34Page) }, "FilterQuery", token);
        Require(searchPlan.CanApply &&
            searchPlan.Files.Single(f => f.Path == path).After.ToString() == grid34Page.Replace("{Bind Name}", "{Bind FilterQuery}"),
            "Renaming a VM query property must update both DataGrid Search and Column Filter. " + searchPlan.Preview);
        const string columnFormat = """<DataGrid ItemsSource="{tx:Bind Rows}"><Column Bind="LabelCode" For| /></DataGrid>""";
        await CheckAttribute(implicitContext, columnFormat, "Format");
        await CheckAttribute(collections24, columnFormat);
        await CheckAttribute(implicitContext, columnFormat.Replace("LabelCode", "CanReturn"));
        await CheckFormHover(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Format="G"/></DataGrid>""",
            "Format", "Column.Format");
        await CheckFormHover(compact, """<ListBox ItemsSource="{Bind Rows}" Filter="CanReturn" LiveFiltering="True"/>""",
            "LiveFiltering", "tx:Items.LiveFiltering");
        await CheckAttribute(forms23, queryGrid);
        await CheckAttribute(forms23, """<local:CustomEditor Search="{tx:Bind Na|}" />""", "Name");
        await CheckAttribute(implicitContext, """<DataGrid ItemsSource="{Binding Rows}" Sea| />""");
        await CheckAttribute(implicitContext, """<ListView xmlns:m="urn:typed-xaml" ItemsSource="{m:Bind Rows}" Gr| />""", "GroupBy");
        await CheckAttribute(implicitContext, """<ListView Loading="True" Load| />""", "LoadingText");
        await CheckAttribute(implicitContext, """<ListView ItemsSource="{tx:Bind Rows}" Loading="{tx:Bind CanE|}" />""", "CanEdit");
        await CheckAttribute(implicitContext, """<ListBox ItemsSource="{tx:Bind Rows}" Filter="Ca|" />""", "CanReturn");
        await CheckAttribute(forms23, """<ListBox ItemsSource="{tx:Bind Rows}" Filter="Ca|" />""");
        await CheckAttribute(typedContext, """<ListView ItemsSource="{tx:Bind Rows}" tx:Items.SortBy="La| desc" />""", "LabelCode", "LabelText");
        await CheckAttribute(implicitContext, """<DataGrid ItemsSource="{tx:Bind Rows}" GroupBy="Ca|" />""", "CanReturn");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}" Search="{Bind Name}" SearchMembers="LabelText, La|" />""", "LabelCode");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}" Search="{Bind Na|}" SearchMembers="LabelText" />""", "Name");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Auto| /></DataGrid>""", "AutoHeader");
        await CheckAttribute(typedContext, """<DataGrid ItemsSource="{tx:Bind Rows}"><tx:Column Bind="LabelCode" Auto| /></DataGrid>""", "AutoHeader");
        await CheckAttribute(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" Header="Code" Auto| /></DataGrid>""");
        await CheckAttribute(forms23, """<DataGrid ItemsSource="{tx:Bind Rows}"><Column Bind="LabelCode" Auto| /></DataGrid>""");
        await CheckFormHover(compact, """<DataGrid ItemsSource="{Bind Rows}" SortBy="LabelCode desc" />""", "SortBy", "tx:Items.SortBy");
        await CheckFormHover(forms23, """<DataGrid ItemsSource="{tx:Bind Rows}" SortBy="LabelCode" />""", "SortBy", null);
        await CheckFormHover(compact, """<DataGrid ItemsSource="{Bind Rows}"><Column Bind="LabelCode" AutoHeader="True"/></DataGrid>""",
            "AutoHeader", "Column.AutoHeader");
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("DataGrid SearchMembers=\"LabelCode, ", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("ListView tx:Items.SortBy=\"", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("ComboBox Filter=\"", true),
            "Trigger only on collection row member positions.");
        await CheckAttribute(compact, "<DataGrid Sel| />", "SelectedItems");
        await CheckAttribute(olderProperties, "<DataGrid Sel| />");
        await CheckAttribute(olderProperties, "<Grid | />", "ColumnSpacing", "Columns", "RowSpacing", "Rows");
        await CheckAttribute(olderProperties, "<StackPanel Spa| />", "Spacing");
        await CheckAttribute(olderProperties, "<Button Sho| />", "ShowBusy");
        await CheckAttribute(olderProperties, "<TextBox Lab| />");
        await CheckAttribute(olderProperties, "<ListBox | />", "DoubleClick", "EmptyText", "ScrollToSelection", "Virtualize");
        await CheckAttribute(typedContext, "<DataGrid Sel| />");
        await CheckAttribute(compact, """<ListBox SelectionMode="Single" Sel| />""");
        await CheckAttribute(compact, """<DataGrid SelectionUnit="Cell" Sel| />""");
        await CheckAttribute(compact, """<DataGrid tx:DataGrid.SelectedItems="{Bind Chosen}" Sel| />""");
        await CheckAttribute(compact, """<ListBox tx:ListBox.SelectedItems="{Bind Chosen}" Sel| />""");
        await CheckAttribute(compact, """<ListBox SelectionMode="Multiple" SelectedItems="{Bind Chos|}" />""", "Chosen");
        await CheckAttribute(compact, """<DataGrid SelectedItems="{Bind Chos|}" />""", "Chosen");
        var customGrid = compact.Solution.WithDocumentText(sourceId, SourceText.From(ModelSource +
            "\nnamespace QuickFixFixture { public class DataGrid : System.Windows.Controls.DataGrid { } }")).GetProject(projectId)!;
        await CheckAttribute(customGrid, "<local:DataGrid Sel| />");
        await CheckAttribute(implicitContext, "<ListView Vir| />", "Virtualize");
        await CheckAttribute(implicitContext, "<DataGrid Vir| />", "Virtualize");
        await CheckAttribute(implicitContext, "<ItemsControl Vir| />");
        await CheckAttribute(implicitContext, """<DataGrid EnableRowVirtualization="False" Vir| />""");
        await CheckAttribute(implicitContext, """<ListBox ScrollViewer.CanContentScroll="True" Vir| />""");
        await CheckAttribute(implicitContext, "<ListView Vir|><ListView.ItemsPanel><ItemsPanelTemplate><StackPanel/></ItemsPanelTemplate></ListView.ItemsPanel></ListView>");
        await CheckAttribute(implicitContext, "<DataGrid Emp| />", "EmptyText");
        await CheckAttribute(implicitContext, "<Button Sho| />", "Shortcut", "ShowBusy", "ShowShortcut");
        await CheckAttribute(implicitContext, "<ContextMenu Inh| />", "InheritDataContext");
        await CheckAttribute(implicitContext, """<ContextMenu DataContext="{Binding}" Inh| />""");
        await CheckAttribute(implicitContext, "<TextBlock Auto| />", "AutoToolTip");
        await CheckAttribute(implicitContext, "<DataGrid Row| />", "RowDoubleClick");
        await CheckAttribute(implicitContext, """<TextBox tx:TextBox.Submit="{Binding SearchCommand}" Sub| />""");
        await CheckAttribute(implicitContext, "<Label F| />", "For");
        await CheckAttribute(implicitContext, """<Button><Button.Template><tx:Template TargetType="Button"><Label F| /></tx:Template></Button.Template></Button>""");
        await CheckAttribute(implicitContext, "<ItemsControl><ItemsControl.ItemTemplate><DataTemplate><Label F| /></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>");
        await CheckAttribute(implicitContext, """<Grid><TextBox Grid.Row="1" C| /></Grid>""", "ClearButton", "Column");
        await CheckAttribute(implicitContext, """<StackPanel><Label For="Ed|"/><TextBox x:Name="Editor"/></StackPanel>""", "Editor");
        await CheckAttribute(implicitContext, """<StackPanel tx:Spacing="4" Spa| />""");
        await CheckAttribute(implicitContext, """<TextBox Placeholder="Hint" P| />""");
        await CheckAttribute(implicitContext, "<local:CustomEditor Pla| />");
        await CheckAttribute(implicitContext, "<StackPanel><TextBox Ce| /></StackPanel>");
        await CheckAttribute(typedContext, "<StackPanel Spa| />");
        await CheckAttribute(typedContext, """<StackPanel><Label For="Ed|"/><TextBox x:Name="Editor"/></StackPanel>""");
        Require(!XamlBindingMemberCompletionProvider.TryGetTrigger("Grid ", typedCharacter: true, out _) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Label For=\"", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Label local:For=\"", true),
            "Automatic completion must leave ordinary control attributes to the stock editor.");

        // Compact styles are independent of the opt-in for bare control properties.
        await CheckAttribute(resourceProject, """<tx:Style Tar| />""", "TargetType");
        await CheckAttribute(resourceProject, """<tx:Style TargetType="Button" Pad| />""", "Padding");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button" Padding="4" Pad| />""");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button" IsMouseO| />""");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button"><tx:When IsMouseO| /></tx:Style>""", "IsMouseOver");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button"><tx:When IsEnabled="False" Opac| /></tx:Style>""", "Opacity", "OpacityMask");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button"><tx:When IsEnabled="False" IsMouseO| /></tx:Style>""");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button"><tx:When Opacity="0.5" IsEna| /></tx:Style>""", "IsEnabled");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button"><tx:When Opac| IsEnabled="False" /></tx:Style>""", "Opacity", "OpacityMask");
        await CheckAttribute(typedContext, """<tx:Style TargetType="Button"><tx:When IsPressed="True" IsEna| /></tx:Style>""");
        await CheckAttribute(typedContext, """<Style TargetType="Button" Pad| />""");
        await CheckAttribute(implicitContext, """<Style TargetType="Button" Pad| />""", "Padding");
        await CheckAttribute(implicitContext, """<Style TargetType="Button"><When IsEna| /></Style>""", "IsEnabled");
        await CheckAttribute(implicitContext, """<Style TargetType="Button"><When IsEnabled="False" Opac| /></Style>""", "Opacity", "OpacityMask");
        await CheckAttribute(implicitContext, """<local:Style TargetType="Button" Pad| />""");
        await CheckAttribute(typedContext, """<tx:Style xmlns:tx="urn:another" TargetType="Button" Pad| />""");
        await CheckAttribute(typedContext, """<ui:Style xmlns:ui="urn:typed-xaml" TargetType="Button" Pad| />""", "Padding");
        await CheckAttribute(typedContext, """<tx:Template Tar| />""", "TargetType");
        const string rowTemplate = """
            <tx:Template TargetType="ListBoxItem">
                <Border x:Name="RowChrome" />
                <tx:When IsSelected="True"><tx:Set ATTRIBUTES /></tx:When>
            </tx:Template>
            """;
        await CheckAttribute(typedContext, rowTemplate.Replace("ATTRIBUTES", "Targe|"), "TargetName");
        var implicitTemplate = rowTemplate.Replace("tx:", "");
        await CheckAttribute(implicitContext, implicitTemplate.Replace("ATTRIBUTES", """TargetName="Row|" """), "RowChrome");
        await CheckAttribute(implicitContext, implicitTemplate.Replace("ATTRIBUTES", """TargetName="RowChrome" Corner|"""), "CornerRadius");
        await CheckAttribute(typedContext, implicitTemplate.Replace("ATTRIBUTES", """TargetName="RowChrome" Corner|"""));
        var nestedTemplate = rowTemplate.Replace("""<Border x:Name="RowChrome" />""",
            """<Border x:Name="RowChrome"><Border.Resources><DataTemplate x:Key="Inner"><TextBlock x:Name="RowText" /></DataTemplate></Border.Resources></Border>""");
        await CheckAttribute(resourceProject, nestedTemplate.Replace("ATTRIBUTES", "TargetName=\"Row|\""), "RowChrome");
        await CheckAttribute(typedContext, rowTemplate.Replace("ATTRIBUTES", "TargetName=\"Row|\""), "RowChrome");
        await CheckAttribute(typedContext, rowTemplate.Replace("ATTRIBUTES", """TargetName="RowChrome" Corner|"""), "CornerRadius");
        await CheckAttribute(typedContext, rowTemplate.Replace("ATTRIBUTES", """TargetName="Missing" Corner|"""));
        await CheckAttribute(typedContext, rowTemplate.Replace("ATTRIBUTES", """TargetName="RowChrome" IsSelec|"""));
        Require(!XamlBindingMemberCompletionProvider.InTypedAttribute("Setter TargetName=\"", true),
            "Named child suggestions should not interfere with stock WPF setters.");

        async Task CheckMembers(string body, string[] expected, params string[] excluded)
        {
            var markup = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", body);
            var at = markup.IndexOf('|');
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext },
                new[] { projectPath }, path, markup.Remove(at, 1), at, token).ConfigureAwait(false);
            var members = list?.Members.ToArray() ?? Array.Empty<string>();
            Require(expected.All(members.Contains) && !excluded.Any(members.Contains) &&
                (list is null || list.Span.Contains(new TextSpan(at, 0))),
                "Unexpected members for " + body + " [" + string.Join(", ", members) + "]");
        }
        await CheckMembers("""<DataGrid ItemsSource="{tx:Bind Rows}" tx:DataGrid.RowDoubleClick="{tx:Call Return(It|)}" />""", new[] { "Item" }, "Parent", "sender");
        await CheckMembers("""<ListBox ItemsSource="{tx:Bind Rows}" tx:ListBox.DoubleClick="{tx:Call Edit(Item.La|)}" />""", new[] { "LabelText" }, "Owner");
        await CheckMembers("""<TextBox tx:TextBox.Submit="{tx:Call Sa|()}" />""", new[] { "SaveAsync" }, "CanEdit", "Name");
        await CheckMembers("""<ListBox SelectionMode="Multiple" tx:ListBox.SelectedItems="{tx:Bind Cho|}" />""", new[] { "Chosen" }, "Name");
        await CheckMembers("""<DataGrid tx:DataGrid.SelectedItems="{tx:Bind Cho|}" />""", new[] { "Chosen" }, "Name");
        await CheckMembers("""<Button Click="{tx:Call Sa|}" />""", new[] { "SaveAsync" }, "CanEdit", "Return");
        await CheckMembers("""<Button Command="{tx:Call |()}" />""", new[] { "Return", "SaveAsync" }, "GetType", "Name", "InvalidResult");
        await CheckMembers("""<Button Click="{tx:Call Sa|" />""", new[] { "SaveAsync" }, "CanEdit");
        await CheckMembers("""<Button Click="{tx:Call Track(sender, |" />""", new[] { "args" }, "Name");
        await CheckMembers("""<Button Click="{tx:Call Edit(|}" />""", new[] { "Name" }, "Rows");
        await CheckMembers("""<Button Click="{tx:Call Edit(|)}" />""", new[] { "Name", "LabelParent" }, "Rows", "CanEdit", "sender");
        await CheckMembers("""<Button Click="{tx:Call Edit(Owner.Na|)}" />""", new[] { "Name" }, "CanEdit");
        await CheckMembers("""<Button Click="{tx:Call Track(sender, |)}" />""", new[] { "args" }, "sender", "Name");
        await CheckMembers("""<ItemsControl ItemsSource="{tx:Bind Rows}"><ItemsControl.ItemTemplate><DataTemplate><Button Command="{tx:Call Parent.Re|()}" /></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>""", new[] { "Return" }, "CanReturn");
        await CheckMembers("""<ItemsControl ItemsSource="{tx:Bind Rows}"><ItemsControl.ItemTemplate><DataTemplate><Button Command="{tx:Call Parent.Return(|)}" /></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>""", new[] { "Item" }, "LabelCode", "Parent");
        await CheckMembers("""<StackPanel><Label tx:Label.For="Ed|"/><TextBox x:Name="Editor"/><ItemsControl><ItemsControl.ItemTemplate><DataTemplate><TextBox x:Name="EditorInTemplate"/></DataTemplate></ItemsControl.ItemTemplate></ItemsControl></StackPanel>""", new[] { "Editor" }, "EditorInTemplate");
        await CheckMembers("""<DataGrid ItemsSource="{tx:Bind Rows}" tx:DataGrid.Columns="LabelText, |" />""", new[] { "LabelCode", "CanReturn" }, "LabelText", "LabelParent");
        await CheckMembers("""<DataGrid ItemsSource="{tx:Bind Rows}" tx:DataGrid.Columns="LabelText, La|" />""", new[] { "LabelCode" }, "LabelText", "LabelParent");
        await CheckMembers("""<DataGrid tx:DataGrid.RowType="local:CheckoutRow" tx:DataGrid.Columns="|, CanReturn" />""", new[] { "LabelText", "LabelCode" }, "CanReturn", "Name");
        await CheckMembers("""<DataGrid tx:Grid.RowType="local:CheckoutRow" tx:DataGrid.Columns="|, CanReturn" />""", new[] { "LabelText", "LabelCode" }, "CanReturn", "Name");
        await CheckMembers("""<DataGrid tx:RowType="local:CheckoutRow" tx:DataGrid.Columns="|, CanReturn" />""", new[] { "LabelText", "LabelCode" }, "CanReturn", "Name");
        await CheckMembers("""<Button xmlns:tx="urn:another" Click="{tx:Call Sa|}" />""", Array.Empty<string>(), "SaveAsync");
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("Button Click=\"{tx:Call Edit(", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Label tx:Label.For=\"", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("DataGrid a:DataGrid.Columns=\"Name,", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Command=\"{Binding Edit(", true),
            "Only typed calls and attached properties should add completion triggers.");

        Require(XamlBindingMemberCompletionProvider.CanTrigger("tx:Bind Path='Owner.", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.CanTrigger("tx:Format 'By {Owner.", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.CanTrigger("ui:Expression Owner.", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.CanTrigger("tx:Async Owner.", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.CanTrigger("tx:Error Nam", typedCharacter: false) &&
            XamlBindingMemberCompletionProvider.CanTrigger("tx:Visible 'Owner is { ", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.CanTrigger("tx:Expression 'Owner is { Name: null, ", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.CanTrigger("= Owner is { Name.", typedCharacter: true) &&
            !XamlBindingMemberCompletionProvider.CanTrigger("tx:Bind Owner.D", typedCharacter: true) &&
            !XamlBindingMemberCompletionProvider.CanTrigger("Binding Owner.", typedCharacter: true),
            "Typing a dot should trigger member lookup only in a typed path.");
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Text=\"{tx:Format 'For {Name}, {Owner.", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Text='{ui:Expression Count > 0 ? Owner.", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Tag=\"{tx:Bind Name}\" Text=\"{Binding Owner.", true),
            "A previous typed attribute must not trigger a lookup inside a stock binding.");
        var afterDot = typedXaml.Replace("Path=Naem", "Path='Owner.'");
        var dotCaret = afterDot.IndexOf("Owner.", StringComparison.Ordinal) + "Owner.".Length;
        var afterDotList = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext },
            new[] { projectPath }, path, afterDot, dotCaret, token).ConfigureAwait(false);
        Require(afterDotList is not null && afterDotList.Span == new TextSpan(dotCaret, 0) &&
            afterDotList.Members.Contains("DisplayTitle"), "Typing Owner. should list child members at the insertion point.");

        var quotedPath = typedXaml.Replace("Path=Naem", "Path='Owner.Dis'");
        var quotedCaret = quotedPath.IndexOf("Dis'", StringComparison.Ordinal) + 3;
        var quotedList = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { typedContext },
            new[] { projectPath }, path, quotedPath, quotedCaret, token).ConfigureAwait(false);
        Require(quotedList is not null && quotedList.Members.SequenceEqual(new[] { "DisplayText", "DisplayTitle" }) &&
            quotedPath.Substring(quotedList.Span.Start, quotedList.Span.Length) == "Dis",
            "Quoted Path completion should preserve the receiver, quote and other binding options.");

        foreach (var (receiver, prefix, expectedNames) in new[]
        {
            ("Owner", "Dis", new[] { "DisplayText", "DisplayTitle" }),
            ("Owner", "DisplayTi", new[] { "DisplayTitle" }),
            ("Owner", "DisplayTe", new[] { "DisplayText" }),
            ("Owner", "D", new[] { "DisplayText", "DisplayTitle" }),
            ("Rowsx", "D", Array.Empty<string>())
        })
            await CheckAttribute(typedContext, "<TextBlock Text=\"{tx:Bind " + receiver + "." + prefix + "|}\" />", expectedNames);

        var renamedTypedContext = typedContext.Solution.WithDocumentText(sourceId,
            SourceText.From(ModelSource.Replace(" Name ", " EquipmentLabel "))).GetProject(projectId)!;
        await CheckAttribute(typedContext, """<TextBlock Text="{tx:Bind Owner.Na|}" />""", "Name");
        await CheckAttribute(renamedTypedContext, """<TextBlock Text="{tx:Bind Owner.Na|}" />""");
        var staleSuggestion = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { renamedTypedContext },
            new[] { projectPath }, path, typedXaml, typedSelection, token).ConfigureAwait(false);
        Require(staleSuggestion is null, "An unchanged typed view retained a correction after a model rename.");

        await VerifyResourcesAsync(typedContext.AddAnalyzerReference(reference), projectPath, path, token).ConfigureAwait(false);
        await VerifyDesignerAsync(typedContext, compact, projectPath, path, token).ConfigureAwait(false);
        await VerifyNavigationAsync(extensionContext, projectPath, path, token).ConfigureAwait(false);
        await VerifyAutomaticSelectionAsync(solution, projectId, configId, projectPath, path, typedXaml, reference)
            .ConfigureAwait(false);
        await VerifyFrameworkAgreementAsync(solution, projectId, configId, projectPath, path, storedXaml, editorSelection,
            expected, typedXaml, typedSelection, reference)
            .ConfigureAwait(false);

        async Task RequireUnavailable(Solution context, string xamlPath, string reason)
        {
            var rejected = await XamlBindingQuickFixProvider.FindProjectFixAsync(context.GetProject(projectId)!, xamlPath,
                EditorXaml, editorSelection, token).ConfigureAwait(false);
            Require(rejected is null, $"Unexpected conversion for {reason}.");
        }
    }

    private static async Task VerifyAutomaticSelectionAsync(Solution solution, ProjectId projectId, DocumentId configId,
        string projectPath, string path, string typedXaml, AnalyzerReference reference)
    {
        var brokenText = SourceText.From(typedXaml.Replace("x:DataType=", "tx:Scope.DataType="));
        var xamlId = solution.GetProject(projectId)!.AdditionalDocumentIds.Single();
        var opened = solution.AddAnalyzerReference(projectId, reference);
        var findings = await AnalyzeAsync(opened, brokenText).ConfigureAwait(false);
        Require(findings.Length == 1 && findings[0].Diagnostic.Id == "TX0215" &&
            brokenText.ToString(findings[0].Diagnostic.Location.SourceSpan) == "Naem",
            "An unsaved first typed binding in an automatic migration candidate should underline the missing property.");

        foreach (var (body, expected, location) in new[]
        {
            ("""<tx:If When="{tx:Bind Name}"><Border/></tx:If>""", "tx:If When", "{tx:Bind Name}"),
            ("""<Border tx:Load="{tx:Bind Name}"/>""", "tx:Load", "{tx:Bind Name}"),
            ("""<Image Source="{Binding Owner.Name}" tx:Image.Phase="1"/>""", "tx:Image.Phase", "tx:Image.Phase"),
            ("""<tx:For Each="{tx:Bind Rows}"><TextBlock Text="{tx:Bind LabelMissing}"/></tx:For>""", "LabelMissing", "LabelMissing")
        })
        {
            var invalid = SourceText.From(typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", body));
            var errors = await AnalyzeAsync(opened, invalid);
            Require(errors.Length == 1 && errors[0].Diagnostic.GetMessage().Contains(expected) &&
                errors[0].Diagnostic.Location.SourceSpan.Start == invalid.ToString().IndexOf(location, StringComparison.Ordinal),
                "Unexpected diagnostics for " + body + " " + string.Join(", ", errors.Select(e => e.Diagnostic + " " + e.Diagnostic.Location.SourceSpan)));
        }

        var validFlow = SourceText.From(typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", """
            <StackPanel>
                <tx:If When="{tx:Bind CanEdit}">
                    <tx:For Each="{tx:Bind Rows}"><TextBlock x:Name="Title" Text="{tx:Bind LabelText}"/></tx:For>
                </tx:If>
                <Border x:Name="Title" tx:Load="{tx:Bind CanEdit}"/>
                <TextBlock x:Name="Title"/>
            </StackPanel>
            """));
        Require((await AnalyzeAsync(opened, validFlow)).IsEmpty,
            "Names repeated in independent conditional and row templates must not collide with view fields.");

        var badStyle = SourceText.From(typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""",
            """<UserControl.Resources><tx:Style TargetType="Button" Pading="4" /></UserControl.Resources>"""));
        var styleErrors = await AnalyzeAsync(opened, badStyle).ConfigureAwait(false);
        Require(styleErrors.Length == 1 && styleErrors[0].Diagnostic.Id == "TX0218" &&
            styleErrors[0].Diagnostic.Location.SourceSpan.Start == badStyle.ToString().IndexOf("Pading", StringComparison.Ordinal),
            "Expected a setter diagnostic at " + badStyle.ToString().IndexOf("Pading", StringComparison.Ordinal) +
            ", received " + string.Join(", ", styleErrors.Select(e => e.Diagnostic + " " + e.Diagnostic.Location.SourceSpan)));
        var goodStyle = SourceText.From(badStyle.ToString().Replace("Pading", "Padding"));
        Require((await AnalyzeAsync(opened, goodStyle).ConfigureAwait(false)).IsEmpty,
            "Repairing an unsaved compact setter should clear its diagnostic.");

        var template = SourceText.From(typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""",
            """
            <UserControl.Resources>
                <tx:Template x:Key="SaveTemplate" TargetType="Button">
                    <Border x:Name="Chrome" />
                    <tx:When IsEnabled="False"><tx:Set TargetName="Chrome" Opacity="0.5" /></tx:When>
                </tx:Template>
            </UserControl.Resources>
            <Button x:Name="Chrome" Template="{StaticResource SaveTemplate}" />
            """));
        Require((await AnalyzeAsync(opened, template).ConfigureAwait(false)).IsEmpty,
            "A named visual inside a compact template should not conflict with a view field.");

        var implicitExtensionPage = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, implicitExtensions: true)));
        var implicitTypo = SourceText.From(typedXaml.Replace("xmlns:tx=\"urn:typed-xaml\" ", "").Replace("{tx:Bind ", "{Bind "));
        var implicitFindings = await AnalyzeAsync(implicitExtensionPage, implicitTypo).ConfigureAwait(false);
        Require(implicitFindings.Length == 1 && implicitFindings[0].Diagnostic.Id == "TX0215" &&
            implicitTypo.ToString(implicitFindings[0].Diagnostic.Location.SourceSpan) == "Naem" &&
            (await AnalyzeAsync(implicitExtensionPage, SourceText.From(implicitTypo.ToString().Replace("Naem", "Name"))).ConfigureAwait(false)).IsEmpty,
            "A bare binding diagnostic should underline the authored typo and clear after an unsaved repair.");

        var implicitPage = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, implicitProperties: true)));
        var implicitStyle = SourceText.From(EditorXaml.Replace("""<TextBlock Text="{Binding Name}" />""",
            """<UserControl.Resources><Style TargetType="Button" Pading="4" /></UserControl.Resources>"""));
        var setterErrors = await AnalyzeAsync(implicitPage, implicitStyle).ConfigureAwait(false);
        Require(setterErrors.Length == 1 && setterErrors[0].Diagnostic.Id == "TX0218" &&
            setterErrors[0].Diagnostic.Location.SourceSpan.Start == implicitStyle.ToString().IndexOf("Pading", StringComparison.Ordinal) &&
            (await AnalyzeAsync(opened, implicitStyle).ConfigureAwait(false)).IsEmpty,
            "A first bare style should report a misspelled setter only with the project option.");
        var bareTemplate = SourceText.From(template.ToString().Replace("tx:", ""));
        Require((await AnalyzeAsync(implicitPage, bareTemplate).ConfigureAwait(false)).IsEmpty,
            "Implicit templates should preserve their own namescope at design time.");
        var badGap = SourceText.From(EditorXaml.Replace("""<TextBlock Text="{Binding Name}" />""",
            """<StackPanel Spacing="-1"><TextBlock /></StackPanel>"""));
        var spacingErrors = await AnalyzeAsync(implicitPage, badGap).ConfigureAwait(false);
        Require(spacingErrors.Length == 1 && spacingErrors[0].Diagnostic.Id == "TX0226" &&
            (await AnalyzeAsync(opened, badGap).ConfigureAwait(false)).IsEmpty,
            "An unsaved bare Spacing should select the page and report invalid lengths only with project opt-in.");
        var goodGap = SourceText.From(badGap.ToString().Replace("-1", "8"));
        Require((await AnalyzeAsync(implicitPage, goodGap).ConfigureAwait(false)).IsEmpty,
            "Repairing an unsaved bare Spacing should clear its diagnostic.");

        var shortcuts = EditorXaml.Replace("""<TextBlock Text="{Binding Name}" />""", """
            <StackPanel>
              <Button Command="{Binding Save}" Shortcut="Ctrl+S"/>
              <Button Command="{Binding Send}" Shortcut="Control+S"/>
            </StackPanel>
            """);
        var conflicts = await AnalyzeAsync(implicitPage, SourceText.From(shortcuts)).ConfigureAwait(false);
        Require(conflicts.Length == 1 && conflicts[0].Diagnostic.Id == "TX0237" &&
            conflicts[0].Diagnostic.Severity == DiagnosticSeverity.Warning &&
            conflicts[0].Diagnostic.Location.SourceSpan.Start == shortcuts.LastIndexOf("Shortcut=", StringComparison.Ordinal),
            "An unsaved duplicate gesture should warn at the second Shortcut.");
        Require((await AnalyzeAsync(implicitPage, SourceText.From(shortcuts.Replace("Control+S", "Ctrl+Enter")))
            .ConfigureAwait(false)).IsEmpty, "The shortcut warning should clear after an unsaved repair.");

        var aliasOnly = SourceText.From(brokenText.ToString().Replace("xmlns:tx=\"urn:typed-xaml\" ", ""));
        var configuredAlias = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, projectAliases: "tx=urn:typed-xaml")));
        var projectDiagnostics = await AnalyzeAsync(configuredAlias, aliasOnly).ConfigureAwait(false);
        Require(projectDiagnostics.Any(diagnostic => diagnostic.Diagnostic.Id == "TX0215"),
            "An alias supplied by the MSBuild project property should participate in live selection. " +
            string.Join("; ", projectDiagnostics.Select(diagnostic => diagnostic.Message)));

        var configurationId = DocumentId.CreateNewId(projectId);
        var jsonOnly = opened.AddAdditionalDocument(configurationId, "xaml-sourcegen.config.json",
            SourceText.From("""{ "parser": { "globalXmlnsPrefixes": { "tx": "urn:typed-xaml" } } }"""),
            filePath: Path.Combine(Path.GetDirectoryName(path)!, "xaml-sourcegen.config.json"));
        Require((await AnalyzeAsync(jsonOnly, aliasOnly).ConfigureAwait(false)).IsEmpty,
            "A JSON-only alias must not change which buffers are eligible for automatic Native selection.");

        var vendorFile = opened.WithAnalyzerConfigDocumentText(configId, SourceText.From(CreateConfig(path,
            itemGroup: "VendorAnalyzerInput", migrationSidecar: "TypedXamlMigrationPage")));
        Require((await AnalyzeAsync(vendorFile, brokenText).ConfigureAwait(false))
            .Any(diagnostic => diagnostic.Diagnostic.Id == "TX0215"),
            "An existing user analyzer file should receive live diagnostics via its separate migration metadata.");

        var repaired = SourceText.From(brokenText.ToString().Replace("Path=Naem", "Path=Name"));
        Require((await AnalyzeAsync(opened, repaired).ConfigureAwait(false)).IsEmpty,
            "An unsaved repair should clear the new diagnostic.");

        const string saveCall = "{tx:Call SaveAsync(), When='CanEdit'}";
        const string parentCall = "{tx:Call Parent.Return(Item), When='Parent.CanEdit &amp;&amp; Item.CanReturn'}";
        const string commands = $$"""
            <StackPanel>
                <Button Content="Save" Command="{{saveCall}}" />
                <ItemsControl ItemsSource="{tx:Bind Rows}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate>
                            <Button Content="Return"
                                    Command="{{parentCall}}" />
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </StackPanel>
            """;
        var commandView = brokenText.ToString().Replace(
            """<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", commands);
        foreach (var (call, member, typo) in new[]
        {
            (saveCall, "SaveAsync", "SvaeAsync"),
            (parentCall, "Parent.Return", "Parent.Retun"),
            (parentCall, "CanReturn", "CanRetun")
        })
        {
            var invalidCall = call.Replace(member, typo);
            var invalid = SourceText.From(commandView.Replace(call, invalidCall));
            var errors = await AnalyzeAsync(opened, invalid).ConfigureAwait(false);
            Require(errors.Length == 1 && errors[0].Diagnostic.Id == "TX0233" &&
                invalid.ToString(errors[0].Diagnostic.Location.SourceSpan) == invalidCall,
                "TX0233 must underline the complete unsaved call. Observed: " +
                string.Join("; ", errors.Select(error => error.Message)));
            Require((await AnalyzeAsync(opened, SourceText.From(commandView)).ConfigureAwait(false)).IsEmpty,
                "An unsaved command repair should clear TX0233.");
        }

        foreach (var option in new[] { "FallbackValue", "TargetNullValue" })
        {
            var priorityBinding = $$"""
                <CheckBox>
                    <CheckBox.IsChecked>
                        <PriorityBinding>
                            <tx:Bind Path="Name"
                                     Mode="OneWay"
                                     {{option}}="M&#97;ybe" />
                        </PriorityBinding>
                    </CheckBox.IsChecked>
                </CheckBox>
                """;
            var invalidReplacement = SourceText.From(brokenText.ToString().Replace(
                """<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", priorityBinding));
            var replacementErrors = await AnalyzeAsync(opened, invalidReplacement).ConfigureAwait(false);
            Require(replacementErrors.Length == 1 && replacementErrors[0].Diagnostic.Id == "TX0215" &&
                invalidReplacement.ToString(replacementErrors[0].Diagnostic.Location.SourceSpan) == "M&#97;ybe",
                "An unsaved " + option + " error should underline the complete authored value. Observed: " +
                string.Join(" | ", replacementErrors.Select(error =>
                    error.Message + " [" + invalidReplacement.ToString(error.Diagnostic.Location.SourceSpan) + "]")));

            var fixedReplacement = SourceText.From(invalidReplacement.ToString().Replace("M&#97;ybe", "True"));
            Require((await AnalyzeAsync(opened, fixedReplacement).ConfigureAwait(false)).IsEmpty,
                "An unsaved " + option + " repair should clear the binding error.");
        }

        var misplacedBinding = SourceText.From(brokenText.ToString().Replace(
            """<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""", """<tx:Bind Path="Name" />"""));
        var misplacedErrors = await AnalyzeAsync(opened, misplacedBinding).ConfigureAwait(false);
        Require(misplacedErrors.Length == 1 && misplacedErrors[0].Diagnostic.Id == "TX0215" &&
            misplacedErrors[0].Message.Contains("object elements are not supported"),
            "Native analysis should reject object-form tx:Bind outside a binding collection.");

        const string ordinaryWithNoMarker = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="QuickFixFixture.View" xmlns:local="clr-namespace:QuickFixFixture">
                <ContentControl>
                    <ContentControl.ContentTemplate>
                        <DataTemplate DataType="{x:Type local:ViewModel}">
                            <TextBlock Text="{Binding Naem}" />
                        </DataTemplate>
                    </ContentControl.ContentTemplate>
                </ContentControl>
            </UserControl>
            """;
        var ordinary = SourceText.From(ordinaryWithNoMarker);
        var automatic = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage", automaticSelection: true, validateBindings: true)));
        Require((await AnalyzeAsync(automatic, ordinary).ConfigureAwait(false)).IsEmpty,
            "Removing the last automatic selection marker should clear typed diagnostics.");

        var explicitSelection = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage", validateBindings: true)));
        Require((await AnalyzeAsync(explicitSelection, ordinary).ConfigureAwait(false))
            .Any(diagnostic => diagnostic.Diagnostic.Id == "TX0210"),
            "A page explicitly selected for compilation should still diagnose an ordinary binding.");

        var stockTypo = ordinaryWithNoMarker.Replace("{Binding Naem}",
            "{Binding Path=Owner.Naem, Mode=OneWay, StringFormat='{}{0}'}");
        var stockFix = await FindStockFix(explicitSelection, stockTypo, "Naem").ConfigureAwait(false);
        Require(stockFix is { SuggestedMember: "Name" } && stockFix.TryApply(stockTypo, out var repairedStock) &&
            repairedStock == stockTypo.Replace("Owner.Naem", "Owner.Name"),
            "The ordinary repair must keep stock markup and change only the misspelled member.");
        Require((await AnalyzeAsync(explicitSelection, SourceText.From(stockTypo.Replace("Owner.Naem", "Owner.Name")))
            .ConfigureAwait(false)).All(diagnostic => diagnostic.Diagnostic.Id != "TX0210"),
            "The corrected ordinary path must pass binding validation.");

        Require(await FindStockFix(automatic, stockTypo, "Naem").ConfigureAwait(false) is { SuggestedMember: "Name" },
            "A stock page with a typed template can get a repair before Native selection.");

        var brokenSuffix = stockTypo.Replace("Owner.Naem", "Owner.Naem.Missing");
        Require(await FindStockFix(explicitSelection, brokenSuffix, "Naem").ConfigureAwait(false) is null,
            "The suggestion must check the rest of the corrected path.");

        var ambiguousTypo = ordinaryWithNoMarker.Replace("{Binding Naem}", "{Binding Choice}");
        Require(await FindStockFix(explicitSelection, ambiguousTypo, "Choice").ConfigureAwait(false) is null,
            "Tied ordinary path repairs should be withheld.");

        var readOnlyTypo = ordinaryWithNoMarker.Replace("TextBlock", "TextBox")
            .Replace("{Binding Naem}", "{Binding DisplayTtile}");
        Require(await FindStockFix(explicitSelection, readOnlyTypo, "DisplayTtile").ConfigureAwait(false) is null,
            "A default TwoWay binding must not get a getter-only repair.");
        var customDefault = readOnlyTypo.Replace("TextBox", "local:CustomEditor");
        Require(await FindStockFix(explicitSelection, customDefault, "DisplayTtile").ConfigureAwait(false) is null,
            "An unknown default binding mode must not get a getter-only repair.");
        var explicitOneWay = customDefault.Replace("{Binding DisplayTtile}", "{Binding DisplayTtile, Mode=OneWay}");
        Require(await FindStockFix(explicitSelection, explicitOneWay, "DisplayTtile").ConfigureAwait(false)
            is { SuggestedMember: "DisplayTitle" },
            "An explicit OneWay binding can use the getter-only repair.");

        var runtimeMember = ordinaryWithNoMarker.Replace("local:ViewModel", "local:BaseModel")
            .Replace("{Binding Naem}", "{Binding Stale}");
        Require(await FindStockFix(explicitSelection, runtimeMember, "Stale").ConfigureAwait(false) is null,
            "A derived runtime source may already provide the member.");

        var validationOff = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage")));
        Require(await FindStockFix(validationOff, stockTypo, "Naem").ConfigureAwait(false) is null,
            "The ordinary repair should follow the ordinary binding validation opt-in.");

        Task<WpfBindingMigrationQuickFix?> FindStockFix(Solution state, string text, string member) =>
            XamlBindingQuickFixProvider.FindProjectFixAsync(state.GetProject(projectId)!, path, text,
                new TextSpan(text.IndexOf(member, StringComparison.Ordinal), 0), CancellationToken.None);

        var excluded = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "Resource")));
        Require((await AnalyzeAsync(excluded, brokenText).ConfigureAwait(false)).IsEmpty,
            "An XAML buffer outside the project selection must not become a typed view.");

        var dictionary = SourceText.From("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml">
                <SolidColorBrush x:Key="Accent" Color="Coral" />
                <TextBlock x:Key="Sample" FontSize="{tx:Resource Accent}" />
            </ResourceDictionary>
            """);
        var stockDictionary = opened.WithAnalyzerConfigDocumentText(configId,
            SourceText.From(CreateConfig(path, itemGroup: "TypedXamlMigrationResourceDictionary")));
        var dictionaryErrors = await AnalyzeAsync(stockDictionary, dictionary).ConfigureAwait(false);
        Require(dictionaryErrors.Length == 1 && dictionaryErrors[0].Diagnostic.Id == "TX0227" &&
            dictionary.ToString(dictionaryErrors[0].Diagnostic.Location.SourceSpan) == "Accent",
            "A classless dictionary with its first unsaved marker should use Native dictionary diagnostics.");

        Task<ImmutableArray<XamlEditorDiagnostic>> AnalyzeAsync(Solution state, SourceText text) =>
            XamlEditorDiagnostics.AnalyzeAsync(state.WithAdditionalDocumentText(xamlId, text).Projects.ToArray(),
                new[] { projectPath }, path, text, CancellationToken.None);
    }

    private static async Task VerifyFrameworkAgreementAsync(Solution singleTarget, ProjectId firstProjectId,
        DocumentId firstConfigId, string projectPath, string path, string storedXaml, TextSpan selection, string expected,
        string typedXaml, TextSpan typedSelection, AnalyzerReference reference)
    {
        const string frameworks = "net48,net481";
        var owners = new[] { projectPath };

        var single = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { singleTarget.GetProject(firstProjectId)! },
            owners, path, EditorXaml, selection, CancellationToken.None).ConfigureAwait(false);
        Require(single is not null, "A project with a single declared target framework did not offer a fix.");

        var projectionId = ProjectId.CreateNewId();
        var withProjection = singleTarget.AddProject(ProjectInfo.Create(projectionId, VersionStamp.Create(),
            "QuickFixFixture", "QuickFixFixture", "Xaml", filePath: projectPath))
            .AddDocument(DocumentId.CreateNewId(projectionId), "Editor.xaml", SourceText.From(storedXaml), filePath: path);
        var projected = withProjection.WithAnalyzerConfigDocumentText(firstConfigId,
            SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage", targetFramework: "net48", targetFrameworks: "net48")));
        var colors = await XamlExpressionColors.FindAsync(projected.Projects.ToArray(), new[] { projectPath },
            path, SourceText.From(typedXaml), CancellationToken.None).ConfigureAwait(false);
        Require(colors.Any(color => color.Kind == XamlExpressionFormats.Identifier),
            "The editor's XAML projection should not suppress classifications from the owning C# project.");
        var withProjectionFix = await FindAgreedAsync(withProjection).ConfigureAwait(false);
        Require(withProjectionFix is not null && withProjectionFix.TryApply(EditorXaml, out var projectedEdit) &&
            projectedEdit == expected, "A same-path XAML editor project suppressed the owning C# project's fix.");

        var firstTarget = singleTarget.WithAnalyzerConfigDocumentText(firstConfigId,
            SourceText.From(CreateConfig(path, targetFramework: "net48", targetFrameworks: frameworks)));
        var (bothTargets, secondProjectId, secondSourceId, secondConfigId) = AddProject(firstTarget, projectPath, path,
            storedXaml, CreateConfig(path, targetFramework: "net481", targetFrameworks: "net481,net48"));

        var agreed = await FindAgreedAsync(bothTargets).ConfigureAwait(false);
        Require(agreed is not null && agreed.TryApply(EditorXaml, out var updated) && updated == expected,
            "The complete target framework set did not offer the expected conversion.");

        await RequireNoAgreementAsync(bothTargets.RemoveProject(secondProjectId), "a missing framework context")
            .ConfigureAwait(false);
        await RequireNoAgreementAsync(bothTargets.RemoveAnalyzerConfigDocument(secondConfigId), "an unloaded framework configuration")
            .ConfigureAwait(false);
        await RequireNoAgreementAsync(bothTargets.WithAnalyzerConfigDocumentText(secondConfigId,
                SourceText.From(CreateConfig(path, targetFramework: "net48", targetFrameworks: frameworks))), "a duplicate active framework")
            .ConfigureAwait(false);
        await RequireNoAgreementAsync(bothTargets.WithAnalyzerConfigDocumentText(secondConfigId,
                SourceText.From(CreateConfig(path, targetFramework: "net481", targetFrameworks: "net481,net9.0-windows"))),
            "conflicting declared target frameworks").ConfigureAwait(false);
        await RequireNoAgreementAsync(bothTargets.WithProjectParseOptions(secondProjectId,
                CSharpParseOptions.Default.WithPreprocessorSymbols("ALTERNATE_FRAMEWORK")),
            "a binding whose type differs by framework").ConfigureAwait(false);

        var typedTargets = bothTargets.WithAnalyzerConfigDocumentText(firstConfigId,
                SourceText.From(CreateConfig(path, itemGroup: "WxsgNativePage", targetFramework: "net48", targetFrameworks: frameworks)))
            .WithAnalyzerConfigDocumentText(secondConfigId,
                SourceText.From(CreateConfig(path, itemGroup: "VendorOwned", migrationSidecar: "TypedXamlMigrationPage",
                    targetFramework: "net481", targetFrameworks: frameworks)));
        Require(await FindAgreedTypedAsync(typedTargets).ConfigureAwait(false) is { SuggestedMember: "Name" },
            "The complete target framework set did not offer the same typed binding correction.");
        var optedOutTarget = typedTargets.WithAnalyzerConfigDocumentText(secondConfigId,
            SourceText.From(CreateConfig(path, itemGroup: "VendorOwned", targetFramework: "net481", targetFrameworks: frameworks)));
        Require(await FindAgreedTypedAsync(optedOutTarget).ConfigureAwait(false) is null,
            "A linked file opted out by one target framework received a typed correction.");
        var memberMarkup = typedXaml.Replace("Path=Naem", "Path=Dis");
        var memberCaret = memberMarkup.IndexOf("Path=Dis", StringComparison.Ordinal) + "Path=Dis".Length;
        Task<WpfBindingMemberCompletion?> ListMembers(Solution active) => XamlBindingMemberCompletionProvider.FindMembersAsync(
            active.Projects.ToArray(), owners, path, memberMarkup, memberCaret, CancellationToken.None);
        var oneTargetHasTitle = typedTargets.WithDocumentText(secondSourceId,
            SourceText.From(ModelSource.Replace("DisplayTitle", "OtherTitle")));
        Require((await ListMembers(oneTargetHasTitle).ConfigureAwait(false)) is { } sharedMembers &&
            sharedMembers.Members.SequenceEqual(new[] { "DisplayText" }),
            "The member list offered a property unavailable in a linked file's second framework.");
        Require(await ListMembers(optedOutTarget).ConfigureAwait(false) is null &&
            await ListMembers(typedTargets.RemoveProject(secondProjectId)).ConfigureAwait(false) is null,
            "The member list ignored an opted-out or missing framework.");

        // A VSIX can open the same view with different row types or package versions.
        var summaryMarkup = typedXaml.Replace("""<TextBlock Text="{tx:Bind Path=Naem, Mode=OneWay}" />""",
            """<DataGrid ItemsSource="{tx:Bind Rows}"><tx:Column Bind="LabelText" Summary="SuM"/></DataGrid>""");
        var summaryStart = summaryMarkup.IndexOf("SuM", StringComparison.Ordinal);
        Task<WpfBindingMemberCompletion?> SummaryMembers(Solution active) => XamlBindingMemberCompletionProvider.FindMembersAsync(
            active.Projects.ToArray(), owners, path, summaryMarkup, summaryStart, CancellationToken.None);
        var summaryTargets = typedTargets.WithAnalyzerConfigDocumentText(firstConfigId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", targetFramework: "net48", targetFrameworks: frameworks, grid35: true)))
            .WithDocumentText(secondSourceId, SourceText.From(ModelSource.Replace("string LabelText", "int LabelText")));
        Require(await SummaryMembers(summaryTargets) is null, "All targets must support column summaries.");
        summaryTargets = summaryTargets.WithAnalyzerConfigDocumentText(secondConfigId, SourceText.From(
            CreateConfig(path, itemGroup: "WxsgNativePage", targetFramework: "net481", targetFrameworks: frameworks, grid35: true)));
        Require(await SummaryMembers(summaryTargets) is { } summaries &&
            summaries.Span == new TextSpan(summaryStart, 3) && summaries.Members.SequenceEqual(new[] { "Count", "Max", "Min" }),
            "Summary completion must replace the full word and offer only aggregates available on both targets.");

        var differingTargets = typedTargets.WithDocumentText(secondSourceId, SourceText.From(ModelSource.Replace(" Name ", " Neam ")));
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(differingTargets.GetProject(secondProjectId)!,
                    path, typedXaml, typedSelection, CancellationToken.None).ConfigureAwait(false) is { SuggestedMember: "Neam" },
            "The second target did not independently offer its different typed binding correction.");
        Require(await FindAgreedTypedAsync(differingTargets).ConfigureAwait(false) is null,
            "The editor accepted different typed binding corrections across target frameworks.");

        await VerifyNavigationAsync(typedTargets, projectPath, path, typedXaml, secondProjectId).ConfigureAwait(false);
        await VerifyLiveDiagnosticCoverageAsync(typedTargets, firstProjectId, secondProjectId, secondSourceId,
            secondConfigId, projectPath, path, typedXaml, reference).ConfigureAwait(false);

        Task<WpfBindingMigrationQuickFix?> FindAgreedTypedAsync(Solution context) =>
            XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(context.Projects.ToArray(), owners,
                path, typedXaml, typedSelection, CancellationToken.None);

        async Task RequireNoAgreementAsync(Solution context, string reason) =>
            Require(await FindAgreedAsync(context).ConfigureAwait(false) is null, $"Unexpected conversion for {reason}.");

        Task<WpfBindingMigrationQuickFix?> FindAgreedAsync(Solution context) =>
            XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(context.Projects.ToArray(), owners,
                path, EditorXaml, selection, CancellationToken.None);
    }

    private static async Task VerifyNavigationAsync(Solution targets, string projectPath, string path,
        string typedXaml, ProjectId secondProjectId)
    {
        var source = ModelSource.Replace("string LabelCode", "string Name")
            .Replace("ViewModel Owner => this;", "ViewModel Owner => this; public CheckoutRow Row => new CheckoutRow();");
        var markup = typedXaml.Replace("""Text="{tx:Bind Path=Naem, Mode=OneWay}" """,
            """Text="{tx:Bind Path='Owner.Name', Mode=OneWay}" Tag="{tx:Bind Row.Name}" ToolTip="{= Name + 'Name'}" """);
        var disk = typedXaml.Replace("Path=Naem", "Path=Name");
        foreach (var project in targets.Projects.ToArray())
            targets = targets.WithDocumentText(project.DocumentIds.Single(), SourceText.From(source))
                .WithAdditionalDocumentText(project.AdditionalDocumentIds.Single(), SourceText.From(disk));

        var viewModelPath = Path.Combine(Path.GetDirectoryName(projectPath)!, "ViewModel.cs");
        var property = new TextSpan(source.LastIndexOf("Name {", StringComparison.Ordinal), 4);
        var pathName = new TextSpan(markup.IndexOf("Name'", StringComparison.Ordinal), 4);
        var expressionName = new TextSpan(markup.IndexOf("Name +", StringComparison.Ordinal), 4);
        var token = CancellationToken.None;
        foreach (var selection in new[] { new TextSpan(pathName.Start + 1, 0), expressionName })
        {
            var target = await Definition(targets, selection).ConfigureAwait(false);
            Require(target is not null && target.Path == viewModelPath && target.Span == property &&
                target.Matches(source) && !target.Matches(ModelSource),
                "Go to Definition must select the matching property in the current C# snapshot.");
        }
        Require(await Definition(targets, new TextSpan(markup.IndexOf("'Name'", StringComparison.Ordinal) + 2, 0))
            .ConfigureAwait(false) is null, "A string literal was treated as a property.");
        var differentDeclaration = targets.WithProjectParseOptions(secondProjectId,
            CSharpParseOptions.Default.WithPreprocessorSymbols("ALTERNATE_FRAMEWORK"));
        Require(await Definition(differentDeclaration, pathName).ConfigureAwait(false) is null &&
            await Definition(targets.RemoveProject(secondProjectId), pathName).ConfigureAwait(false) is null,
            "Go to Definition must wait for a common declaration in all owning frameworks.");

        Require(await XamlPropertyQuickInfoProvider.FindAsync(targets.Projects.ToArray(), new[] { projectPath },
                path, markup, expressionName.Start, token).ConfigureAwait(false) is { } expressionInfo &&
            expressionInfo.Span == expressionName &&
            await XamlPropertyQuickInfoProvider.FindAsync(differentDeclaration.Projects.ToArray(), new[] { projectPath },
                path, markup, pathName.Start, token).ConfigureAwait(false) is null,
            "Expression hover must agree on the property type across frameworks.");

        var searches = await XamlBindingNavigation.FindPropertiesAsync(targets, viewModelPath, () => SourceText.From(source),
            new TextSpan(property.Start + 1, 0), token).ConfigureAwait(false);
        Require(searches.Length == 2, "Each target must resolve the selected C# property in its own compilation.");
        var differentUse = source.Replace("ViewModel Owner => this;", "ViewModel Owner => this; public object Read() => Name;");
        var linked = differentDeclaration;
        foreach (var project in linked.Projects.ToArray())
            linked = linked.WithDocumentText(project.DocumentIds.Single(), SourceText.From(differentUse));
        var sharedUse = new TextSpan(differentUse.IndexOf("Name;", StringComparison.Ordinal) + 1, 0);
        Require((await XamlBindingNavigation.FindPropertiesAsync(linked, viewModelPath, () => SourceText.From(differentUse),
            sharedUse, token).ConfigureAwait(false)).IsEmpty,
            "A linked C# usage resolving to different declarations cannot share a reference list.");
        var open = new Dictionary<string, SourceText?>(StringComparer.OrdinalIgnoreCase);
        var saved = XamlBindingNavigation.FindReferences(searches, open, token);
        Require(saved.Length == 1 && saved[0].Path == path && saved[0].Matches(disk),
            "The same XAML reference across two target frameworks should appear once.");
        open[path] = SourceText.From(markup);
        var hits = XamlBindingNavigation.FindReferences(searches, open, token);
        Require(hits.Select(hit => hit.Span).SequenceEqual(new[] { pathName, expressionName }) &&
            hits.All(hit => hit.Path == path && hit.Matches(markup) && !hit.Matches(disk)) &&
            hits[0].Label != hits[1].Label,
            "Find References must include unsaved path and expression reads and exclude Row.Name and literals.");
        var mixed = markup.Replace("<TextBlock ", "<StackPanel><TextBlock Uid=\"Name\" ")
            .Replace("</UserControl>", "<TextBlock Text=\"{Binding Owner.Name}\" Tag=\"{Binding Name, ElementName=Unknown}\" /></StackPanel></UserControl>");
        open[path] = SourceText.From(mixed);
        var preview = XamlRenamePreview.Create(searches, open, "DisplayName", token);
        var sections = preview.Split(new[] { "Needs review" }, StringSplitOptions.None);
        Require(sections.Length == 2 &&
            sections[0].Split(new[] { "Name → DisplayName" }, StringSplitOptions.None).Length == 4 &&
            sections[0].Contains("Binding TX07") && sections[0].Contains(path) &&
            sections[1].Contains("TX07") && !sections[1].Contains("→"),
            "Rename must deduplicate both frameworks, map typed and ordinary reads, and separate uncertain sources. " + preview);
        Require(!XamlRenamePreview.Create(searches, open, "Owner", token).Contains("→") &&
            !XamlRenamePreview.Create(searches, open, "invalid name", token).Contains("→") &&
            !XamlRenamePreview.Create(searches.RemoveAt(0), open, "DisplayName", token).Contains("→"),
            "A conflicting name, invalid name or missing framework allowed edits.");
        var duplicateTarget = targets.AddAdditionalDocument(DocumentId.CreateNewId(secondProjectId),
            "Duplicate.xaml", SourceText.From(disk), filePath: Path.Combine(Path.GetDirectoryName(path)!, ".", "Editor.xaml"));
        var duplicates = await XamlBindingNavigation.FindPropertiesAsync(duplicateTarget, viewModelPath,
            () => SourceText.From(source), property, token).ConfigureAwait(false);
        var ambiguous = XamlRenamePreview.Create(duplicates, open, "DisplayName", token);
        Require(duplicates.Length == 2 && ambiguous.Contains("Needs review") && !ambiguous.Contains("→"),
            "A duplicate path in one framework silently removed it from the rename agreement check.");
        open[path] = SourceText.From(mixed.Replace("</UserControl>", string.Empty));
        Require(XamlRenamePreview.Create(searches, open, "DisplayName", token).Contains("Needs review"),
            "A page with a parse error must not silently disappear from the preview.");
        var otherTarget = targets.WithAdditionalDocumentText(
            targets.GetProject(secondProjectId)!.AdditionalDocumentIds.Single(), SourceText.From(markup));
        var differing = await XamlBindingNavigation.FindPropertiesAsync(otherTarget, viewModelPath, () => SourceText.From(source),
            new TextSpan(property.Start + 1, 0), token).ConfigureAwait(false);
        open.Clear();
        var noReference = targets;
        foreach (var project in targets.Projects)
            noReference = noReference.WithAdditionalDocumentText(project.AdditionalDocumentIds.Single(), SourceText.From("<Grid />"));
        var outdated = await XamlBindingNavigation.FindPropertiesAsync(noReference, viewModelPath,
            () => SourceText.From(source), property, token).ConfigureAwait(false);
        Require(outdated.Length == 2 && XamlRenamePreview.Create(outdated, open, "DisplayName", token).Contains(path),
            "A missing closed file was ignored because the saved snapshot contained no references.");
        var changedTarget = noReference.WithAdditionalDocumentText(
            noReference.GetProject(outdated[1].Project.Id)!.AdditionalDocumentIds.Single(), SourceText.From(markup));
        var changed = await XamlBindingNavigation.FindPropertiesAsync(changedTarget, viewModelPath,
            () => SourceText.From(source), property, token).ConfigureAwait(false);
        Require(changed.Length == 2 && XamlRenamePreview.Create(changed, open, "DisplayName", token).Contains("Needs review"),
            "An old first target with no references masked the second framework's changed text.");
        Require(differing.Length == 2 && !XamlRenamePreview.Create(differing, open, "DisplayName", token).Contains("→"),
            "Inconsistent saved snapshots allowed edits.");
        Require(!XamlRenamePreview.Create(searches, open, "DisplayName", token).Contains("→"),
            "A saved Roslyn snapshot without its original file must not be proposed.");
        open[path] = null;
        Require(!XamlRenamePreview.Create(searches, open, "DisplayName", token).Contains("→"),
            "A missing open snapshot must block rename proposals for that file.");
        Require(XamlBindingNavigation.FindReferences(searches, open, token).IsEmpty,
            "An unavailable open buffer must not silently fall back to a saved file.");
        Require((await XamlBindingNavigation.FindPropertiesAsync(targets, viewModelPath, () => SourceText.From(ModelSource),
            property, token).ConfigureAwait(false)).IsEmpty, "A stale C# document offered references.");

        Task<XamlBindingNavigation.Target?> Definition(Solution solution, TextSpan selection) =>
            XamlBindingNavigation.FindDefinitionAsync(solution.Projects.ToArray(), new[] { projectPath },
                path, markup, selection, token);
    }

    private static async Task VerifyLiveDiagnosticCoverageAsync(Solution targets, ProjectId firstId, ProjectId secondId,
        DocumentId secondSourceId, DocumentId secondConfigId, string projectPath, string path, string typedXaml, AnalyzerReference reference)
    {
        const string frameworks = "net48,net481";
        var owners = new[] { projectPath };
        var firstXamlId = targets.GetProject(firstId)!.AdditionalDocumentIds.Single();
        var secondXamlId = targets.GetProject(secondId)!.AdditionalDocumentIds.Single();
        var current = SourceText.From(typedXaml);
        var both = targets.AddAnalyzerReference(firstId, reference).AddAnalyzerReference(secondId, reference)
            .WithAdditionalDocumentText(firstXamlId, current).WithAdditionalDocumentText(secondXamlId, current);
        var shared = FindDiagnostic(await Analyze(both, current, owners).ConfigureAwait(false));
        Require(shared.Message == shared.Diagnostic.GetMessage(), "Identical diagnostics should appear once without a target suffix.");

        var differentSuggestions = both.WithDocumentText(secondSourceId, SourceText.From(ModelSource.Replace(" Name ", " Neam ")));
        var suggestions = await Analyze(differentSuggestions, current, owners).ConfigureAwait(false);
        Require(suggestions.Length == 2 &&
            suggestions.Any(finding => finding.Message.Contains("'Name'?") && finding.Message.EndsWith(" (net48)", StringComparison.Ordinal)) &&
            suggestions.Any(finding => finding.Message.Contains("'Neam'?") && finding.Message.EndsWith(" (net481)", StringComparison.Ordinal)) &&
            suggestions[0].Diagnostic.Location.SourceSpan == suggestions[1].Diagnostic.Location.SourceSpan,
            "Different suggestions for one token should retain their correct target labels.");

        var valid = SourceText.From(typedXaml.Replace("Path=Naem", "Path=Name"));
        var oneTarget = both.WithAdditionalDocumentText(firstXamlId, valid).WithAdditionalDocumentText(secondXamlId, valid)
            .WithDocumentText(secondSourceId, SourceText.From(ModelSource.Replace(" Name ", " EquipmentLabel ")));
        var different = FindDiagnostic(await Analyze(oneTarget, valid, owners).ConfigureAwait(false));
        Require(different.Message.EndsWith(" (net481)", StringComparison.Ordinal),
            "The failing target should retain its diagnostic while the other target is clean.");
        Require(valid.ToString(different.Diagnostic.Location.SourceSpan) == "Name",
            "Framework attribution changed the authored diagnostic span.");

        var partial = FindDiagnostic(await Analyze(oneTarget.RemoveProject(firstId), valid, owners).ConfigureAwait(false));
        Require(partial.Message == different.Message, "An unloaded target suppressed a confirmed diagnostic or removed its label.");

        var faultedTarget = oneTarget.AddAnalyzerReference(firstId, new FaultedAnalyzerReference());
        var surviving = FindDiagnostic(await Analyze(faultedTarget, valid, owners).ConfigureAwait(false));
        Require(surviving.Message == different.Message, "One target's unavailable analyzer suppressed a confirmed peer diagnostic.");

        var stale = await Analyze(oneTarget.WithAdditionalDocumentText(secondXamlId, current), valid, owners).ConfigureAwait(false);
        Require(stale.IsEmpty, "An older AdditionalFile snapshot produced a live diagnostic.");

        var disabled = oneTarget.WithAnalyzerConfigDocumentText(secondConfigId, SourceText.From(CreateConfig(path,
            enabled: false, itemGroup: "WxsgNativePage", targetFramework: "net481", targetFrameworks: frameworks)));
        Require((await Analyze(disabled, valid, owners).ConfigureAwait(false)).IsEmpty,
            "An opted-out target produced a live diagnostic.");

        var (duplicate, duplicateId, _, _) = AddProject(oneTarget, projectPath, path, valid.ToString(),
            CreateConfig(path, itemGroup: "WxsgNativePage", targetFramework: "net481", targetFrameworks: frameworks));
        duplicate = duplicate.AddAnalyzerReference(duplicateId, reference);
        Require((await Analyze(duplicate, valid, owners).ConfigureAwait(false)).IsEmpty,
            "Two workspace projects for the same owner and framework were treated as a proven target.");

        var linkedPath = Path.Combine(Path.GetDirectoryName(projectPath)!, "second-owner", Path.GetFileName(projectPath));
        var linked = oneTarget.WithProjectFilePath(secondId, linkedPath)
            .WithAnalyzerConfigDocumentText(secondConfigId, SourceText.From(CreateConfig(path,
                itemGroup: "WxsgNativePage", targetFramework: "net481")));
        Require((await Analyze(linked, valid, owners).ConfigureAwait(false)).IsEmpty,
            "A workspace project that does not own the XAML contributed a diagnostic.");
        var linkedFinding = FindDiagnostic(await Analyze(linked, valid, new[] { projectPath, linkedPath }).ConfigureAwait(false));
        Require(linkedFinding.Message.EndsWith(" (" + linkedPath + ": net481)", StringComparison.Ordinal),
            "Linked owners with identical names need distinguishable labels.");

        static XamlEditorDiagnostic FindDiagnostic(ImmutableArray<XamlEditorDiagnostic> entries)
        {
            Require(entries.Length == 1 && entries[0].Diagnostic.Id == "TX0215",
                "The live editor should show one compiled binding diagnostic.");
            return entries[0];
        }

        Task<ImmutableArray<XamlEditorDiagnostic>> Analyze(Solution solution, SourceText text, string[] actualOwners) =>
            XamlEditorDiagnostics.AnalyzeAsync(solution.Projects.ToArray(), actualOwners, path, text, CancellationToken.None);
    }

    private static (Solution Solution, ProjectId ProjectId, DocumentId SourceId, DocumentId ConfigId) AddProject(
        Solution solution, string projectPath, string xamlPath, string storedXaml, string config)
    {
        var projectId = ProjectId.CreateNewId();
        var sourceId = DocumentId.CreateNewId(projectId);
        var xamlId = DocumentId.CreateNewId(projectId);
        var configId = DocumentId.CreateNewId(projectId);
        var root = Path.GetDirectoryName(projectPath)!;
        var references = new[]
        {
            typeof(object).Assembly.Location,
            typeof(INotifyPropertyChanged).Assembly.Location,
            typeof(DependencyObject).Assembly.Location,
            typeof(UIElement).Assembly.Location,
            typeof(UserControl).Assembly.Location,
            typeof(MarkupExtension).Assembly.Location
        }.Distinct(StringComparer.OrdinalIgnoreCase).Select(file => MetadataReference.CreateFromFile(file));

        solution = solution
            .AddProject(projectId, "QuickFixFixture", "QuickFixFixture", LanguageNames.CSharp)
            .WithProjectFilePath(projectId, projectPath)
            .WithProjectCompilationOptions(projectId, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(projectId, references)
            .AddDocument(sourceId, "ViewModel.cs", SourceText.From(ModelSource), filePath: Path.Combine(root, "ViewModel.cs"))
            .AddAdditionalDocument(xamlId, "Editor.xaml", SourceText.From(storedXaml), filePath: xamlPath)
            .AddAnalyzerConfigDocument(configId, ".globalconfig", SourceText.From(config),
                filePath: Path.Combine(root, projectId.Id.ToString("N"), ".globalconfig"));
        return (solution, projectId, sourceId, configId);
    }

    private static string CreateConfig(string path, bool enabled = true, string? backend = null,
        string itemGroup = "TypedXamlMigrationPage", bool designTime = true, string targetFramework = "net48",
        string targetFrameworks = "", bool automaticSelection = false, bool validateBindings = false, string projectAliases = "",
        string migrationSidecar = "", bool implicitProperties = false, bool implicitExtensions = false,
        bool selectionShorthand = true, bool forms = true, bool advancedForms = true, bool collections = true,
        bool grid35 = false, bool grid37 = false, bool grid38 = false, bool grid39 = false) =>
        $"""
        is_global = true
        build_property.TypedXamlEnabled = {enabled}
        build_property.DesignTimeBuild = {designTime}
        build_property.TypedXamlValidateBindings = {validateBindings}
        {(forms ? "build_property._TypedXamlSupportsForms = true" : "")}
        {(forms && advancedForms ? "build_property._TypedXamlSupportsAdvancedForms = true" : "")}
        {(forms && advancedForms && collections ? "build_property._TypedXamlSupportsCollectionViews = true" : "")}
        {(forms && advancedForms && collections ? "build_property._TypedXamlSupportsCollections25 = true" : "")}
        {(forms && advancedForms && collections ? "build_property._TypedXamlSupportsColumnEditors = true" : "")}
        {(forms && advancedForms && collections ? "build_property._TypedXamlSupportsEditableColumns = true" : "")}
        {(forms && advancedForms && collections ? "build_property._TypedXamlSupportsButtonStyles = true" : "")}
        {(grid35 ? "build_property._TypedXamlSupportsGrid34 = true\nbuild_property._TypedXamlSupportsGrid35 = true" : "")}
        {(grid37 ? "build_property._TypedXamlSupportsGrid37 = true" : "")}
        {(grid38 ? "build_property._TypedXamlSupportsGrid38 = true" : "")}
        {(grid38 ? "build_property._TypedXamlSupportsEditor36 = true" : "")}
        {(grid39 ? "build_property._TypedXamlSupportsGrid39 = true" : "")}
        {(selectionShorthand ? "build_property._TypedXamlSupportsSelectionShorthand = true" : "")}
        build_property.TypedXamlImplicitProperties = {implicitProperties}
        build_property.TypedXamlImplicitExtensions = {implicitExtensions}
        build_property._TypedXamlCompilerXmlnsPrefixes = {projectAliases}
        build_property.SkipCompilerExecution = true
        {(backend is null ? "" : "build_property.TypedXamlBackend = " + backend)}
        build_property.TypedXamlDesignTimeTargetFramework = {targetFramework}
        build_property.TypedXamlDesignTimeTargetFrameworks = {targetFrameworks}

        [{path.Replace('\\', '/')}]
        build_metadata.AdditionalFiles.SourceItemGroup = {itemGroup}
        build_metadata.AdditionalFiles.TypedXamlAutomaticSelection = {automaticSelection}
        build_metadata.AdditionalFiles.TargetPath = Editor.xaml
        build_metadata._TypedXamlMigrationContext.SourceItemGroup = {migrationSidecar}
        build_metadata._TypedXamlMigrationContext.TargetPath = Editor.xaml
        """;

    private sealed class FaultedAnalyzerReference : AnalyzerReference
    {
        public override string? FullPath => null;
        public override object Id => this;
        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzers(string language) => GetAnalyzersForAllLanguages();
        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzersForAllLanguages() =>
            throw new IOException("Fixture analyzer is unavailable.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

[ExportLanguageService(typeof(XamlEditorLanguageMarker), "Xaml")]
internal sealed class XamlEditorLanguageMarker : ILanguageService
{
}
