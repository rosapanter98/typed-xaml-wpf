using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.TableManager;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.Commanding;
using Microsoft.VisualStudio.Text.Editor.Commanding.Commands;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;

namespace TypedXaml.VisualStudioLiveSmoke;

[Export(typeof(IWpfTextViewCreationListener))]
[ContentType("XAML")]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class DiagnosticsObserver : IWpfTextViewCreationListener
{
    private const string SourceIdentifier = "TypedXaml.Wpf.VisualStudio.XamlDiagnostics";
    private const string DiagnosticCode = "TX0215";
    private const string OrdinaryDiagnosticCode = "TX0210";
    private const string CommandParameterCode = "TX0225";
    private const string CommandCallCode = "TX0233";
    private const string ResourceTypeDiagnosticCode = "TX0227";
    private const string ResourceTypeMessage = "which cannot be assigned";
    private const string DiagnosticHelp = "https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Diagnostics.md#";
    private const int DefaultWaitSeconds = 18;
    private static readonly string[] DiagnosticCodes =
        [DiagnosticCode, OrdinaryDiagnosticCode, ResourceTypeDiagnosticCode, CommandParameterCode, CommandCallCode];

    // There is no d:DataContext or explicit model type. The only source for
    // ProbeTitle and the provider is the constructor in Editor311.cs.
    private const string Editor311Page =
        "<UserControl x:Class=\"LiveDiagnosticsFixture.Editor311View\"\r\n" +
        "    xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\r\n" +
        "    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\r\n" +
        "    xmlns:local=\"clr-namespace:LiveDiagnosticsFixture\"\r\n" +
        "    xmlns:ui=\"clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls\"\r\n" +
        "    xmlns:tx=\"urn:typed-xaml\" tx:Scope.DataType=\"Auto\">\r\n" +
        "  <StackPanel>\r\n" +
        "    <TextBlock Text=\"{tx:Bind ProbeTitle}\"/>\r\n" +
        "    <local:CaptionEditor x:Name=\"LoanEditor\"/>\r\n" +
        "    <TextBlock Text=\"{Bind #LoanEditor.DisplayCaption}\"/>\r\n" +
        "    <ui:AutoCompleteBox DisplayMemberPath=\"Company.CompanyName\" SuggestAsync=\"{tx:Handler FindBorrowersAsync}\"/>\r\n" +
        "  </StackPanel>\r\n" +
        "</UserControl>";

    private readonly ITextDocumentFactoryService documents;
    private readonly IViewTagAggregatorFactoryService tagFactory;
    private readonly ITableManager errors;
    private readonly ILightBulbBroker broker;
    private readonly ICompletionBroker? completionBroker;
    private readonly IAsyncQuickInfoBroker? quickInfoBroker;
    private readonly IVsEditorAdaptersFactoryService? editorAdapters;
    private readonly ISuggestedActionCategorySet codeFixCategory;
    private readonly ITextBufferUndoManagerProvider undoManagers;
    [ImportMany]
    internal Lazy<IAsyncQuickInfoSourceProvider, System.Collections.Generic.IDictionary<string, object>>[] QuickInfoSources = null!;
    [Import(AllowDefault = true)]
    internal IEditorCommandHandlerServiceFactory? CommandFactory = null!;
    private bool started;

    [ImportingConstructor]
    public DiagnosticsObserver(ITextDocumentFactoryService documents, IViewTagAggregatorFactoryService tagFactory,
        ITableManagerProvider tables, ILightBulbBroker broker, ISuggestedActionCategoryRegistryService categories,
        ITextBufferUndoManagerProvider undoManagers, [Import(AllowDefault = true)] ICompletionBroker? completionBroker,
        [Import(AllowDefault = true)] IAsyncQuickInfoBroker? quickInfoBroker,
        [Import(AllowDefault = true)] IVsEditorAdaptersFactoryService? editorAdapters)
    {
        this.documents = documents;
        this.tagFactory = tagFactory;
        errors = tables.GetTableManager(StandardTables.ErrorsTable);
        this.broker = broker;
        this.completionBroker = completionBroker;
        this.quickInfoBroker = quickInfoBroker;
        this.editorAdapters = editorAdapters;
        codeFixCategory = categories.CreateSuggestedActionCategorySet(new[] { PredefinedSuggestedActionCategoryNames.CodeFix });
        this.undoManagers = undoManagers;
    }

    public void TextViewCreated(IWpfTextView view)
    {
        var run = ReadPath("TYPED_XAML_LIVE_RUN");
        var fixture = ReadPath("TYPED_XAML_LIVE_FIXTURE");
        if (run is null || fixture is null || !Directory.Exists(run) || !File.Exists(fixture) ||
            !string.Equals(Path.GetFileName(fixture), "Live.xaml", StringComparison.OrdinalIgnoreCase))
            return;

        _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
        {
            using var process = Process.GetCurrentProcess();
            var processId = process.Id;
            try
            {
                ITextDocument? document = null;
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (started || view.IsClosed) return;
                    document = FindDocument(view);
                    if (document is not null) break;
                    await Task.Delay(250);
                }

                if (document is null || !PathsEqual(document.FilePath, fixture)) return;
                started = true;
                var diagnosticSeconds = DiagnosticTimeoutSeconds(process.MainModule.FileVersionInfo);
                Write(run, $"Editor. PID={processId}; File={document.FilePath}; ContentType={document.TextBuffer.ContentType.TypeName}; DiagnosticSeconds={diagnosticSeconds}");
                using var stop = new CancellationTokenSource();
                var responsiveness = Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_MEMBER_COMPLETION") == "1"
                    ? ObserveDispatcherAsync(view.VisualElement.Dispatcher, run, stop.Token)
                    : Task.CompletedTask;
                try
                {
                    await ObserveAsync(run, fixture, document.TextBuffer, view, diagnosticSeconds);
                }
                finally
                {
                    stop.Cancel();
                    await responsiveness;
                }
                Write(run, $"PRIMARY_COMPLETE=True; PID={processId};");
            }
            catch (Exception exception)
            {
                Write(run, $"PRIMARY_COMPLETE=False; PID={processId}; {exception}");
            }
        });
    }

    // The isolated desktop gets no input. In an idle VS session even short editor
    // continuations can wait for seconds. Sample the UI queue from a worker during
    // functional checks only. Keep one request outstanding and never count samples
    // as progress toward the host's inactivity deadline.
    private static async Task ObserveDispatcherAsync(Dispatcher dispatcher, string run, CancellationToken stop)
    {
        var samples = 0;
        long longest = 0;
        var delay = new Stopwatch();
        try
        {
            while (true)
            {
                await Task.Delay(35, stop).ConfigureAwait(false);
                delay.Restart();
                await dispatcher.InvokeAsync(() =>
                {
                    longest = Math.Max(longest, delay.ElapsedMilliseconds);
                    samples++;
                }, DispatcherPriority.Normal, stop).Task.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Write(run, $"Dispatcher.Samples={samples}; MaxWaitMs={longest}");
    }

    // The VS broker can cancel a tooltip when the private desktop has no foreground
    // window. Supply a fixed trigger to the installed provider as a separate check.
    private sealed class HoverRequest(ITextView view, SnapshotPoint point) : IAsyncQuickInfoSession
    {
        public ITextView TextView => view;
        public PropertyCollection Properties { get; } = new();
        public QuickInfoSessionOptions Options => QuickInfoSessionOptions.None;
        public QuickInfoSessionState State => QuickInfoSessionState.Calculating;
        public bool HasInteractiveContent => false;
        public System.Collections.Generic.IEnumerable<object> Content => Array.Empty<object>();
        public ITrackingSpan ApplicableToSpan => point.Snapshot.CreateTrackingSpan(point.Position, 0, SpanTrackingMode.EdgeExclusive);
        public event EventHandler<QuickInfoSessionStateChangedEventArgs> StateChanged { add { } remove { } }
        public ITrackingPoint? GetTriggerPoint(ITextBuffer target) => target == point.Snapshot.TextBuffer
            ? point.Snapshot.CreateTrackingPoint(point.Position, PointTrackingMode.Positive) : null;
        public SnapshotPoint? GetTriggerPoint(ITextSnapshot target) => GetTriggerPoint(target.TextBuffer)?.GetPoint(target);
        public Task DismissAsync() => Task.CompletedTask;
    }

    private ITextDocument? FindDocument(IWpfTextView view)
    {
        if (documents.TryGetTextDocument(view.TextDataModel.DocumentBuffer, out var document))
            return document;
        foreach (var buffer in view.BufferGraph.GetTextBuffers(candidate => candidate.ContentType.IsOfType("XAML")))
            if (documents.TryGetTextDocument(buffer, out document))
                return document;
        return null;
    }

    private static int DiagnosticTimeoutSeconds(FileVersionInfo ide)
    {
        // On hosted 17.14, even successful reanalysis of a small edit can take 15–17 seconds.
        // Keep the host's independent progress and overall deadlines in force.
        var hosted2022 = ide.FileMajorPart == 17 && ide.FileMinorPart == 14 &&
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";
        return hosted2022 ? 36 : DefaultWaitSeconds;
    }

    private async Task ObserveAsync(string run, string fixture, ITextBuffer buffer, IWpfTextView view, int diagnosticSeconds)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        using var tags = tagFactory.CreateTagAggregator<IErrorTag>(view);
        var initial = buffer.CurrentSnapshot.GetText();
        var initialHash = HashFile(fixture);
        await WaitUntilAsync(view, "Typed XAML Error List registration",
            () => errors.Sources.Count(source => source.Identifier == SourceIdentifier) == 1);
        var source = errors.Sources.Single(item => item.Identifier == SourceIdentifier);
        var release = CheckLoadedRelease(run, source);
        using var table = new ErrorListObserver(source);
        const string stockMember = "StockName";
        const string stockTypo = "StcokName";
        const string stock = "Text=\"{Binding " + stockMember + "}\"";
        var stockOffset = AttributeStart(stock);
        var stockMemberOffset = stockOffset + stock.IndexOf(stockMember, StringComparison.Ordinal);

        // An empty Error List can also mean the project has not loaded yet.
        // Wait for the extension to classify a bound property before editing C#.
        var checkMembers = Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_MEMBER_COMPLETION") == "1";
        var checkEditor311 = Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_EDITOR311") == "1";
        if (checkMembers)
            await ObserveColorsAsync();
        else
            await Task.Delay(1800);
        await WaitForClearAsync("clean baseline");
        Write(run, "Baseline.NoDiagnosticRow=True; NoErrorTag=True");
        Capture(run, "before-valid", view);

        if (Environment.GetEnvironmentVariable("TYPED_XAML_MEASURE_EDITOR") == "1")
        {
            await MeasureEditorAsync();
            return;
        }
        await ObserveModelRenameAsync();
        var reports = Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_BINDING_REPORTS") == "1";
        var propertiesPassed = !checkMembers || await CheckFeatureAsync("QuickInfo", () =>
            ObserveQuickInfoAsync(initial, AttributeStart("Text=\"{tx:Bind Name}\"") + "Text=\"{tx:Bind ".Length, "QuickInfo"));
        if (reports)
            propertiesPassed &= await CheckFeatureAsync("Fallback.QuickInfo", ObserveFallbackAsync);
        await ObserveTypoAsync("Root", "Text=\"{tx:Bind Name}\"", "Name", "Nmae");
        await ObserveTypoAsync("DataGridColumn", "Binding=\"{tx:Bind Equipment, Mode=OneWay}\"", "Equipment", "Equipemnt");
        await ObserveTypoAsync("GridViewColumn", "DisplayMemberBinding=\"{tx:Bind Equipment}\"", "Equipment", "Equipemnt");
        await ObserveTypoAsync("GridViewCellTemplate", "Text=\"{tx:Bind Location}\"", "Location", "Locaiton");
        if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_ORDINARY_QUICK_ACTION") == "1")
            await ObserveOrdinaryQuickActionAsync();
        // A clean buffer alone cannot prove the built-in XAML schema provider is active.
        // Deliberately misspell an attached member, then require all three declarations to clear.
        const string gridCell = "tx:Grid.Cell";
        const string gridTypo = "tx:Grid.Clel";
        var gridOffset = AttributeStart("tx:Grid.Rows=\"Auto,*\" tx:Grid.Columns=\"200,*\"");
        var gridCellOffset = AttributeStart(gridCell + "=\"0,0\"");
        var gridEnd = AttributeStart("</Grid>");
        try
        {
            Replace(buffer, gridCellOffset, gridCell, gridTypo);
            await WaitUntilAsync(view, "XAML schema error on " + gridTypo, () =>
                tags.GetTags(new SnapshotSpan(buffer.CurrentSnapshot, gridCellOffset, gridTypo.Length)).Any());
            AssertBuffer(initial.Remove(gridCellOffset, gridCell.Length).Insert(gridCellOffset, gridTypo), "Grid schema typo");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            RestoreTypo(gridCellOffset, gridTypo, gridCell);
        }
        await WaitUntilAsync(view, "Grid attached members after repair", () =>
            !tags.GetTags(new SnapshotSpan(buffer.CurrentSnapshot, gridOffset, gridEnd - gridOffset)).Any());
        AssertBuffer(initial, "Grid schema repair");

        const string parentCall = "{tx:Call Parent.Return(Item), When='Parent.CanEdit &amp;&amp; Item.CanReturn'}";
        var brokenCall = parentCall.Replace("Parent.Return", "Parent.Retun");
        var callOffset = AttributeStart(parentCall);
        try
        {
            Replace(buffer, callOffset, parentCall, brokenCall);
            await WaitForDiagnosticAsync("ParentCommand", CommandCallCode, "EC_ERROR", PredefinedErrorTypeNames.OtherError,
                callOffset, brokenCall, "Retun", requireValueInMessage: false);
            AssertBuffer(initial.Replace(parentCall, brokenCall), "Parent command typo");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            RestoreTypo(callOffset, brokenCall, parentCall);
        }

        const string quotedExpression = "Text=\"{tx:Expression Code='Name.Length > 0 ? &quot;Ready&quot; : &quot;Empty&quot;'}\"";
        const string originalCondition = "Name.Length > 0";
        const string invalidCondition = "Nmae != null";
        var expressionOffset = AttributeStart(quotedExpression) + quotedExpression.IndexOf(originalCondition, StringComparison.Ordinal);
        try
        {
            Replace(buffer, expressionOffset, originalCondition, invalidCondition);
            await WaitForDiagnosticAsync("QuotedExpression", "TX0201", "EC_ERROR", PredefinedErrorTypeNames.OtherError,
                expressionOffset, "Nmae", "Did you mean 'Name'?");
            Capture(run, "after-unsaved-expression-typo", view);
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            RestoreTypo(expressionOffset, invalidCondition, originalCondition);
        }
        const string barrier = "Tag=\"{Binding " + stockMember + "}\"";
        const string barrierTypo = "StockNmae";
        var barrierOffset = AttributeStart(barrier) + barrier.IndexOf(stockMember, StringComparison.Ordinal);
        try
        {
            Replace(buffer, stockMemberOffset, stockMember, stockTypo);
            await WaitForDiagnosticAsync("OrdinaryBinding", OrdinaryDiagnosticCode, "EC_WARNING", PredefinedErrorTypeNames.Warning,
                stockMemberOffset, stockTypo, "is not an instance property");
            AssertBuffer(initial.Remove(stockMemberOffset, stockMember.Length).Insert(stockMemberOffset, stockTypo),
                "Ordinary binding typo");
            Capture(run, "after-unsaved-ordinary-typo", view);

            // Publish the corrected Text binding and the second warning in one buffer change
            // so the immediate tagger clear cannot be mistaken for successful reanalysis.
            using (var edit = buffer.CreateEdit())
            {
                if (!edit.Replace(stockMemberOffset, stockTypo.Length, stockMember) ||
                    !edit.Replace(barrierOffset, stockMember.Length, barrierTypo))
                    throw new InvalidOperationException("The fixture buffer refused the ordinary binding recovery edit.");
                edit.Apply();
            }
            AssertBuffer(initial.Remove(barrierOffset, stockMember.Length).Insert(barrierOffset, barrierTypo),
                "Ordinary binding recovery with a second warning");
            await WaitForDiagnosticAsync("OrdinaryBinding.Reanalysis", OrdinaryDiagnosticCode, "EC_WARNING",
                PredefinedErrorTypeNames.Warning, barrierOffset, barrierTypo, "is not an instance property");

            var snapshot = buffer.CurrentSnapshot;
            var originalLine = snapshot.GetLineFromPosition(stockMemberOffset);
            var originalColumn = stockMemberOffset - originalLine.Start.Position;
            const string originalMessage = "Binding path '" + stockTypo + "':";
            if (table.Find(fixture, OrdinaryDiagnosticCode).Any(row =>
                    row.Line == originalLine.LineNumber && row.Column == originalColumn ||
                    row.Message.IndexOf(originalMessage, StringComparison.Ordinal) >= 0) ||
                GetDiagnosticTags(tags, snapshot).Any(tag =>
                    tag.Tooltip.IndexOf(originalMessage, StringComparison.Ordinal) >= 0 ||
                    tag.Span.Start.Position == stockMemberOffset &&
                    string.Equals(tag.Type, PredefinedErrorTypeNames.Warning, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The original ordinary binding warning survived reanalysis.");

            var expressionLine = snapshot.GetLineFromPosition(AttributeStart(quotedExpression));
            var expressionRows = table.Find(fixture, "TX0201").Where(row => row.Line == expressionLine.LineNumber).ToArray();
            var expressionTags = tags.GetTags(expressionLine.Extent).Select(tag =>
                tag.Tag.ErrorType + ": " + TooltipText(tag.Tag.ToolTipContent)).Distinct().ToArray();
            if (expressionRows.Length != 0 || expressionTags.Length != 0)
                throw new InvalidOperationException("Quoted expression has editor diagnostics: " +
                    string.Join(" | ", expressionRows.Select(row => row.Message).Concat(expressionTags)));
            Write(run, $"QuotedExpression.Line={expressionLine.LineNumber + 1}; ReactiveErrorListRows=0; EditorErrorTags=0; ReanalysisVerified=True");

            // The stock warning above proves the repaired buffer was analyzed again.
            if (tags.GetTags(new SnapshotSpan(snapshot, gridOffset, gridEnd - gridOffset)).Any())
                throw new InvalidOperationException("The repaired Grid attached members retained editor diagnostics.");
            Write(run, "GridSchema.Rows=True; Columns=True; Cell=True; TypoDetected=True; Repair=True; DiskIntact=True");

            var callLine = snapshot.GetLineFromPosition(callOffset);
            if (table.Find(fixture, CommandCallCode).Any() || tags.GetTags(callLine.Extent).Any())
                throw new InvalidOperationException("The repaired parent command retained editor diagnostics.");
            Write(run, "ParentCommand.Repair.RowCleared=True; TagCleared=True; DiskIntact=True; ReanalysisVerified=True");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            RestoreTypo(stockMemberOffset, stockTypo, stockMember);
            RestoreTypo(barrierOffset, barrierTypo, stockMember);
        }
        await WaitForClearAsync("ordinary binding: cleared TX0210 row and warning underline");
        AssertBuffer(initial, "Ordinary binding cleanup");
        Write(run, "OrdinaryBinding.Repair.RowCleared=True; TagCleared=True; BufferRestored=True; DiskIntact=True; ReanalysisVerified=True");

        await ObserveResourceKeyAsync("ResourceKey", "Background=\"{tx:Resource Key='SafeBrush'}\"", "after-unsaved-resource-key");
        await ObserveResourceKeyAsync("StyleTriggerResource", "Value=\"{tx:Resource Key='SafeBrush'}\"", "after-unsaved-trigger-resource-key");
        await ObserveCommandParameterAsync("CommandParameter", "x:Static ", "HorizontalAlignment.Right",
            "System.Windows.HorizontalAlignment", "after-unsaved-command-parameter", barrierTypo);
        await ObserveCommandParameterAsync("TypeCommandParameter", "x:Type TypeName=", "Button",
            "System.Type", "after-unsaved-type-command-parameter", "StcokNmae");

        await ObserveReplacementAsync("FallbackValue");
        await ObserveReplacementAsync("TargetNullValue");

        await ObserveMigrationAsync("Migration", stockMember, stock, "Text=\"{Bind StockName, Mode=OneWay}\"");
        await ObserveMigrationAsync("Migration.EditableDefault", "EditableName",
            "Text=\"{Binding EditableName}\"", "Text=\"{Bind EditableName}\"");
        await ObserveMigrationAsync("Migration.EditablePropertyChanged", "EditableName",
            "Text=\"{Binding EditableName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"",
            "Text=\"{Bind EditableName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        const string typedName = "Text=\"{tx:Bind Name}\"";
        var compactStart = AttributeStart(typedName);
        await ApplyQuickActionAsync(compactStart + typedName.IndexOf("tx:Bind", StringComparison.Ordinal) + 1,
            "Use compact spelling 'Bind'", initial.Remove(compactStart, typedName.Length)
                .Insert(compactStart, "Text=\"{Bind Name}\""), "CompactBinding");
        UndoTo(initial, "CompactBinding");
        Write(run, "CompactBinding.QuickAction.Applied=True; OneUndoRestoredBinding=True; DiskIntact=True");
        Capture(run, "after-repair", view);

        if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_COMPLETION") == "1")
        {
            // The 17.8 editor offers stock named options after the comma.
            var stockOption = Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_VS_FLOOR") == "1"
                ? "{Binding StockName, }"
                : "{Binding StockName, Mo}";
            // Each expected miss restores the editor before returning false. Record the other cases too.
            var passed = await CheckCompletionAsync("StockExtension", "{B}", "Binding");
            passed &= await CheckCompletionAsync("StockOption", stockOption, "Mode");
            passed &= await CheckCompletionAsync("TypedExtension", "{tx:B}", "Bind");
            passed &= await CheckCompletionAsync("TypedOption", "{tx:Bind StockName, De}", "Debounce");
            passed &= await CheckCompletionAsync("ExpressionExtension", "{tx:Exp}", "Expression");
            passed &= await CheckCompletionAsync("VisibleExtension", "{tx:Vis}", "Visible", property: "Visibility");
            passed &= await CheckCompletionAsync("VisibleOption", "{tx:Visible true, Anc}", "AncestorType", property: "Visibility");
            Write(run, $"Completion.Passed={passed}");
        }

        if (checkMembers)
        {
            var passed = await CheckCompletionAsync("TypedMembers", "{tx:Bind Path='Sto', Mode=OneWay}", "StockName", commitPrefix: "Sto");
            passed &= await CheckCompletionAsync("ConditionalMember", "{tx:Expression 'Name?.Len ?? 0'}", "Length", commitPrefix: "Len");
            passed &= await CheckCompletionAsync("ImplicitBind", "{Bind Sto}", "StockName", commitPrefix: "Sto");
            passed &= await CheckCompletionAsync("ImplicitCall", "", "SaveAsync", commitPrefix: "Sa",
                element: "<Button Command=\"{Call Sa()}\" />");
            passed &= await CheckCompletionAsync("EnterSubmit", "", "SaveAsync", commitPrefix: "Sa",
                element: "<TextBox Submit=\"{Call Sa()}\" />");
            passed &= await CheckCompletionAsync("ImplicitVisible", "{Visible CanE}", "CanEdit",
                property: "Visibility", commitPrefix: "CanE");
            passed &= await CheckCompletionAsync("PropertyPattern", "{tx:Visible 'Name is { Len: > 0 }'}", "Length",
                property: "Visibility", commitPrefix: "Len");
            passed &= await CheckCompletionAsync("Method", "", "SaveAsync", commitPrefix: "Sa",
                element: "<Button Command=\"{tx:Call Sa()}\" />");
            passed &= await CheckCompletionAsync("Argument", "", "StockName", commitPrefix: "Sto",
                element: "<Button Click=\"{tx:Call Rename(Sto)}\" />");
            passed &= await CheckCompletionAsync("Label", "", "EquipmentField", commitPrefix: "Equ",
                element: "<StackPanel><Label tx:Label.For=\"Equ\"/><TextBox x:Name=\"EquipmentField\"/></StackPanel>");
            passed &= await CheckCompletionAsync("Columns", "", "Location", commitPrefix: "Lo",
                element: "<DataGrid ItemsSource=\"{tx:Bind Rows}\" tx:DataGrid.Columns=\"Equipment, Lo\"/>");
            passed &= await CheckCompletionAsync("CompactColumn", "", "Location", commitPrefix: "Lo",
                element: "<DataGrid ItemsSource=\"{Bind Rows}\"><Column Header=\"Where\" Bind=\"Lo\" /></DataGrid>");
            passed &= await CheckCompletionAsync("EditableColumn", "", "Borrower", commitPrefix: "Bo",
                element: "<DataGrid ItemsSource=\"{Bind Rows}\"><Column Bind=\"Bo\" IsReadOnly=\"False\" /></DataGrid>");
            passed &= await CheckCompletionAsync("RowArgument", "", "Item", commitPrefix: "It",
                element: "<DataGrid RowDoubleClick=\"{Call Return(It)}\" ItemsSource=\"{Bind Rows}\" />");
            passed &= await CheckCompletionAsync("ClearButton", "", "ClearButton", commitPrefix: "Clea",
                element: "<TextBox Clea=\"True\" />");
            passed &= await CheckCompletionAsync("ImplicitProperty", "", "Spacing", commitPrefix: "Spa",
                element: "<StackPanel Spa=\"8\" />");
            if (Version.TryParse(Environment.GetEnvironmentVariable("TYPED_XAML_RELEASE_VSIX_VERSION"), out var vsix) &&
                vsix.Major >= 2)
                passed &= await CheckCompletionAsync("SelectionShorthand", "", "SelectedItems", commitPrefix: "SelectedIte",
                    element: "<DataGrid ItemsSource=\"{Bind Rows}\" SelectedIte=\"{Bind Chosen}\" />");
            if (vsix >= new Version(2, 2))
            {
                passed &= await CheckCompletionAsync("FieldLabel", "", "Label", commitPrefix: "Lab",
                    element: "<TextBox Lab=\"Equipment\" />");
                passed &= await CheckCompletionAsync("ResponsiveGrid", "", "StackBelow", commitPrefix: "StackB",
                    element: "<Grid Columns=\"*,*\" StackB=\"480\" />");
                passed &= await CheckCompletionAsync("ButtonShortcut", "", "Shortcut", commitPrefix: "Shor",
                    element: "<Button Command=\"{Binding Save}\" Shor=\"Ctrl+S\" />");
            }
            if (vsix >= new Version(2, 3))
            {
                passed &= await CheckCompletionAsync("AutoFitGrid", "", "MinColumnWidth", commitPrefix: "MinC",
                    element: "<Grid MinC=\"220\" />");
                passed &= await CheckCompletionAsync("DateLabel", "", "Label", commitPrefix: "Lab",
                    element: "<DatePicker Lab=\"Due date\" />");
            }
            if (vsix >= new Version(2, 4))
            {
                passed &= await CheckCompletionAsync("CollectionSort", "", "Location", commitPrefix: "Lo",
                    element: "<DataGrid ItemsSource=\"{Bind Rows}\" SortBy=\"Lo desc\" />");
                passed &= await CheckCompletionAsync("CollectionSearch", "", "SearchMembers", commitPrefix: "SearchM",
                    element: "<ListBox ItemsSource=\"{Bind Rows}\" SearchM=\"Equipment\" />");
            }
            if (vsix >= new Version(3, 5))
            {
                passed &= await CheckCompletionAsync("ColumnSummary", "", "Count", commitPrefix: "Cou",
                    element: "<DataGrid ItemsSource=\"{Bind Rows}\"><Column Bind=\"Equipment\" Summary=\"Cou\" /></DataGrid>");
                passed &= await CheckCompletionAsync("ColumnSort", "", "Descending", commitPrefix: "Desce",
                    element: "<DataGrid ItemsSource=\"{Bind Rows}\"><Column Bind=\"Equipment\" Sort=\"Desce\" /></DataGrid>");
            }
            if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_GRID39") == "1")
            {
                passed &= await CheckCompletionAsync("FilterHeaderDelay", "", "FilterHeaderDelay", commitPrefix: "FilterHeaderD",
                    element: "<DataGrid ItemsSource=\"{Bind Rows}\" FilterHeaders=\"True\" FilterHeaderD=\"150\"><Column Bind=\"Equipment\"/></DataGrid>");
                passed &= await CheckCompletionAsync("GridSearchMode", "", "Find", commitPrefix: "Fin",
                    element: "<DataGrid ItemsSource=\"{Bind Rows}\" Search=\"{Bind StockName}\" SearchMembers=\"Equipment\" SearchMode=\"Fin\"/>");
            }
            if (checkEditor311)
                passed &= await CheckFeatureAsync("Editor311", ObserveCompletions311Async);
            passed &= await CheckCompletionAsync("CompactStyle", "", "Padding", commitPrefix: "Pad",
                element: "<Button><Button.Style><tx:Style TargetType=\"Button\" Pad=\"4\" /></Button.Style></Button>");
            passed &= await CheckCompletionAsync("ImplicitStyle", "", "Padding", commitPrefix: "Pad",
                element: "<Button><Button.Style><Style TargetType=\"Button\" Pad=\"4\" /></Button.Style></Button>");
            passed &= await CheckCompletionAsync("ImplicitTemplateTarget", "", "ItemChrome", commitPrefix: "ItemC",
                element: "<ListBoxItem><ListBoxItem.Template><Template TargetType=\"ListBoxItem\">" +
                    "<When IsSelected=\"True\"><Set TargetName=\"ItemC\" Background=\"Blue\" /></When>" +
                    "<Border x:Name=\"ItemChrome\"/></Template></ListBoxItem.Template></ListBoxItem>");
            passed &= await CheckCompletionAsync("TemplateTarget", "", "ItemChrome", commitPrefix: "ItemC",
                element: "<ListBoxItem><ListBoxItem.Template><tx:Template TargetType=\"ListBoxItem\">" +
                    "<tx:When IsSelected=\"True\">" +
                    "<tx:Set TargetName=\"ItemC\" Background=\"Blue\" /></tx:When><Border x:Name=\"ItemChrome\"/>" +
                    "</tx:Template></ListBoxItem.Template></ListBoxItem>");
            if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_COMPACT") == "1")
                passed &= await CheckFeatureAsync("CompactView", ObserveCompactViewAsync);
            else
                passed &= await CheckFeatureAsync("Import", () => CheckCompletionAsync("Import", "{tx:Bind Sto}", "StockName", commitPrefix: "Sto", import: true));
            passed &= propertiesPassed;
            Write(run, $"MemberCompletion.Passed={passed}");
        }

        var checkNavigation = Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_NAVIGATION") == "1";
        var checkViewPreview = Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_TYPE_VIEW") == "1";
        if (checkNavigation || checkViewPreview)
            await ObserveNavigationAsync();

        async Task<bool> CheckFeatureAsync(string name, Func<Task<bool>> check)
        {
            try { return await check(); }
            catch (Exception failure)
            {
                Write(run, $"{name}.Passed=False; {failure}");
                AssertBuffer(initial, name);
                return false;
            }
        }

        async Task ObserveColorsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var start = AttributeStart("Text=\"{tx:Bind Name}\"") + "Text=\"{tx:Bind ".Length;
            using var colors = tagFactory.CreateTagAggregator<IClassificationTag>(view);
            var property = new SnapshotSpan(buffer.CurrentSnapshot, start, 4);
            try
            {
                await WaitUntilAsync(view, "the Typed XAML identifier classification", () =>
                    colors.GetTags(property).Any(tag => tag.Tag.ClassificationType.IsOfType("TypedXaml.Identifier") &&
                        tag.Span.GetSpans(property.Snapshot).Any(span => span == property)), timeoutSeconds: 120);
            }
            catch (TimeoutException)
            {
                Write(run, "Colors.Observed=" + string.Join(", ", colors.GetTags(property)
                    .Select(t => t.Tag.ClassificationType.Classification + " " + t.Span.GetSpans(property.Snapshot))));
                throw;
            }
            if (colors.GetTags(new SnapshotSpan(buffer.CurrentSnapshot, stockMemberOffset, stockMember.Length))
                .Any(tag => tag.Tag.ClassificationType.Classification.StartsWith("TypedXaml.", StringComparison.Ordinal)))
                throw new InvalidOperationException("Typed colors were applied to an ordinary WPF binding.");
            Write(run, "Colors.TypedIdentifier=True; StockUntouched=True");

            Capture(run, "typed-colors", view);
        }

        async Task MeasureEditorAsync()
        {
            // Start with a classified, project-backed snapshot. Measure the actual MEF
            // provider without popup positioning or mouse dwell time.
            await ObserveColorsAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var start = AttributeStart("Text=\"{tx:Bind Name}\"") + "Text=\"{tx:Bind ".Length;
            var expression = AttributeStart("Name.Length");
            var provider = QuickInfoSources.Single(s => s.Metadata.TryGetValue("Name", out var name) &&
                Equals(name, "Typed XAML property Quick Info")).Value;
            using var source = provider.TryCreateQuickInfoSource(buffer);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var watch = new Stopwatch();
            void Record(string operation, int index) =>
                Write(run, $"EditorTiming.{operation}[{index}]={watch.ElapsedTicks * 1000000L / Stopwatch.Frequency}");

            for (var i = 0; i <= 10; i++)
            {
                var offset = i % 2 == 0 ? start : expression;
                var request = new HoverRequest(view, new SnapshotPoint(buffer.CurrentSnapshot, offset + 1));
                watch.Restart();
                var item = await Task.Run(() => source.GetQuickInfoItemAsync(request, timeout.Token));
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                watch.Stop();
                if (item?.Item as string != "string EditorModel.Name" + Environment.NewLine + "Name of the selected equipment." ||
                    item.ApplicableToSpan.GetSpan(buffer.CurrentSnapshot) != new SnapshotSpan(buffer.CurrentSnapshot, offset, 4))
                    throw new InvalidOperationException($"Hover {i} did not resolve the selected property.");
                Record("Hover", i);
            }

            var current = "Name";
            try
            {
                // Alternate equal-length errors so neither a stale tag nor an eager clear counts.
                for (var i = 0; i <= 6; i++)
                {
                    var typo = i % 2 == 0 ? "Nmae" : "Namx";
                    watch.Restart();
                    Replace(buffer, start, current, typo);
                    current = typo;
                    await WaitForDiagnosticAsync("Timing", DiagnosticCode, "EC_ERROR", PredefinedErrorTypeNames.OtherError,
                        start, typo, string.Empty, pollMilliseconds: 20);
                    watch.Stop();
                    Record("Diagnostic", i);
                }
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (current != "Name") Replace(buffer, start, current, "Name");
                AssertBuffer(initial, "Editor timings");
            }
        }

        async Task<bool> ObserveCompactViewAsync()
        {
            // Replace the entire editor snapshot so no declarations from Live.xaml can supply context.
            const string page = "<UserControl x:Class=\"LiveDiagnosticsFixture.Live\" DataType=\"EditorModel\">\r\n" +
                "    <StackPanel><TextBlock Text=\"{Bind Name}\"/>\r\n" +
                "        <DataGrid ItemsSource=\"{Bind Rows}\"><Column Bind=\"Location\"/></DataGrid>\r\n" +
                "    </StackPanel>\r\n</UserControl>";
            var offset = page.IndexOf("Name", StringComparison.Ordinal);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Replace(buffer, 0, initial, page.Replace("Name", "Nmae"));
            try
            {
                await WaitForDiagnosticAsync("CompactView", DiagnosticCode, "EC_ERROR",
                    PredefinedErrorTypeNames.OtherError, offset, "Nmae", "'Name'");
                Replace(buffer, offset, "Nmae", "Name");
                await WaitForClearAsync("compact view repair");
                await ObserveQuickInfoAsync(page, offset, "CompactView.QuickInfo");
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Replace(buffer, 0, buffer.CurrentSnapshot.GetText(), initial);
                AssertBuffer(initial, "Compact view cleanup");
            }

            return await CheckCompletionAsync("CompactView", "", "Location", commitPrefix: "Lo",
                element: page.Replace("Location", "Lo"), wholeView: true);
        }

        async Task<bool> ObserveFallbackAsync()
        {
            // Exercise a changed route in the open buffer without saving or rebuilding the view.
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            const string stockEditor = "{Binding EditableName}";
            const string typedEditor = "{tx:Bind EditableName, Mode=TwoWay}";
            var offset = initial.IndexOf(stockEditor, StringComparison.Ordinal);
            var changed = initial.Replace(stockEditor, typedEditor);
            Replace(buffer, offset, stockEditor, typedEditor);
            try
            {
                return await ObserveQuickInfoAsync(changed, offset + typedEditor.IndexOf("Mode", StringComparison.Ordinal),
                    "Fallback.QuickInfo", typedEditor);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Replace(buffer, offset, typedEditor, stockEditor);
                AssertBuffer(initial, "Fallback Quick Info cleanup");
            }
        }

        async Task<bool> ObserveQuickInfoAsync(string page, int start, string scenario, string? fallback = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var quickInfo = quickInfoBroker ?? throw new InvalidOperationException("The XAML view did not supply Quick Info.");
            var marker = new SnapshotPoint(buffer.CurrentSnapshot, start + 1);
            var at = marker.Snapshot == view.TextSnapshot ? marker :
                view.BufferGraph.MapUpToSnapshot(marker, PointTrackingMode.Positive, PositionAffinity.Successor, view.TextSnapshot)
                ?? throw new InvalidOperationException("The bound property is missing from the editor view.");
            var originalCaret = view.Caret.Position.VirtualBufferPosition;
            IAsyncQuickInfoSession? session = null;
            try
            {
                view.Caret.MoveTo(at);
                view.Caret.EnsureVisible();
                var point = view.TextSnapshot.CreateTrackingPoint(at.Position, PointTrackingMode.Positive);
                using var providerTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var summary = "string EditorModel.Name" + Environment.NewLine + "Name of the selected equipment.";
                var provider = QuickInfoSources.Single(source => source.Metadata.TryGetValue("Name", out var name) &&
                    Equals(name, "Typed XAML property Quick Info")).Value;
                using var source = provider.TryCreateQuickInfoSource(buffer);
                var request = new HoverRequest(view, marker);
                var item = await Task.Run(() => source.GetQuickInfoItemAsync(request, providerTimeout.Token));
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var span = fallback is null ? new SnapshotSpan(buffer.CurrentSnapshot, start, 4) :
                    new SnapshotSpan(buffer.CurrentSnapshot, page.IndexOf(fallback, StringComparison.Ordinal), fallback.Length);
                if (item?.Item is not string expected || item.ApplicableToSpan.GetSpan(buffer.CurrentSnapshot) != span)
                    throw new InvalidOperationException($"Unexpected {scenario} content or span. " + item?.Item);
                if (fallback is null)
                {
                    if (reports ? !expected.StartsWith(summary + Environment.NewLine, StringComparison.Ordinal) : expected != summary)
                        throw new InvalidOperationException("Expected property type and summary. " + expected);
                    Write(run, $"{scenario}.Provider=True; Type=True; Summary=True; Applicable=True");
                }
                if (reports)
                {
                    var code = fallback is null ? "direct-one-way" : "two-way-disabled";
                    if (!expected.Contains($"[{code}]") ||
                        (fallback is not null && !expected.Contains("TypedXamlDirectTwoWayBindings")))
                        throw new InvalidOperationException($"Missing {code} explanation. " + expected);
                    Write(run, $"{scenario}.Decision={code}; Applicable=True");
                }

                // A cold provider can consume most of its budget before the broker even starts.
                using var brokerTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                session = await quickInfo.TriggerQuickInfoAsync(view, point, QuickInfoSessionOptions.None, brokerTimeout.Token);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var visible = session?.State == QuickInfoSessionState.Visible;
                if (visible && !session!.Content.OfType<string>().Contains(expected))
                    throw new InvalidOperationException("The visible session lost the bound property details.");
                var fromBroker = visible;
                if (!visible)
                {
                    var result = await quickInfo.GetQuickInfoItemsAsync(view, point, brokerTimeout.Token);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    fromBroker = result?.Items?.OfType<string>().Contains(expected) == true &&
                        result.ApplicableToSpan?.GetSpan(view.TextSnapshot).Contains(at) == true;
                }
                Write(run, $"{scenario}.Broker={fromBroker}; Visible={visible}");
            }
            finally
            {
                if (session is not null) await session.DismissAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                view.Caret.MoveTo(originalCaret);
            }
            AssertBuffer(page, scenario);
            return true;
        }

        async Task<bool> ObserveCompletions311Async()
        {
            var passed = await Complete("Auto311", "tx:Bind ", "ProbeTitle", "ProbeT");
            passed &= await Complete("NamedElement311", "#", "LoanEditor", "LoanEd");
            passed &= await Complete("NamedProperty311", "#LoanEditor.", "DisplayCaption", "DisplayC");
            passed &= await Complete("SuggestionHandler311", "tx:Handler ", "FindBorrowersAsync", "FindB", "FindBorrowersWithoutToken");
            passed &= await Complete("SuggestionPath311", "Company.", "CompanyName", "CompanyN");
            return passed;

            Task<bool> Complete(string scenario, string anchor, string name, string prefix, string? rejected = null)
            {
                var start = Editor311Page.IndexOf(anchor + name, StringComparison.Ordinal);
                if (start < 0 || !name.StartsWith(prefix, StringComparison.Ordinal))
                    throw new InvalidOperationException("Invalid editor probe for " + scenario);
                start += anchor.Length;
                var page = Editor311Page.Remove(start + prefix.Length, name.Length - prefix.Length);
                return CheckCompletionAsync(scenario, "", name, commitPrefix: prefix, element: page, wholeView: true,
                    commitStart: start, rejectedItem: rejected);
            }
        }

        async Task ObserveNavigationAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token = timeout.Token;
            if (checkViewPreview)
            {
                using var action = await FindActionAsync(view, buffer, initial.IndexOf("x:Class", StringComparison.Ordinal) + 2,
                    "Type this view");
                var preview = await action.GetPreviewAsync(token);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (!action.HasPreview || preview is not string text ||
                    !text.Contains("LiveDiagnosticsFixture.EditorModel") || !text.Contains("{Bind StockName, Mode=OneWay}") ||
                    !text.Contains("{Bind EditableName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}") ||
                    !text.Contains("Keep in WPF"))
                    throw new InvalidOperationException("The view preview lost the model, conversion or unchanged bindings.");
                AssertBuffer(initial, "Type this view preview");
                Write(run, "Navigation.TypeViewPreview=True; RuntimeType=True; Untouched=True; DiskIntact=True");
                if (!checkNavigation) return;
                // Only the private full-navigation fixture has a known runtime model.
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                InvokeTypeView(action, accept: false);
                AssertBuffer(initial, "Type this view cancel");
                view.ViewScroller.EnsureSpanVisible(new SnapshotSpan(buffer.CurrentSnapshot, stockOffset, stock.Length),
                    EnsureSpanVisibleOptions.AlwaysCenter);
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                Capture(run, "before-type-view", view);
                InvokeTypeView(action, accept: true);
                var converted = initial.Replace(stock, "Text=\"{Bind StockName, Mode=OneWay}\"")
                    .Replace("{Binding EditableName}", "{Bind EditableName}")
                    .Replace("{Binding EditableName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}",
                        "{Bind EditableName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}");
                AssertBuffer(converted, "Type this view apply");
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                Capture(run, "after-type-view", view);
                UndoTo(initial, "Type this view");
                Write(run, "Navigation.TypeViewApplied=True; CancelUnchanged=True; Confirmed=True; OneUndo=True; DiskIntact=True");
                if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_EDITOR38") == "1")
                    await ObserveEditor38Async();
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
            }
            var modelPath = Path.Combine(Path.GetDirectoryName(fixture)!, "Views.cs");
            var modelHash = HashFile(modelPath);
            var offset = AttributeStart("Text=\"{tx:Bind Name}\"") + "Text=\"{tx:Bind ".Length;
            // Shift both references only in the editor. A saved-file lookup would select the wrong columns.
            Replace(buffer, offset, "Name", "  Name");
            try
            {
                using var definition = await FindActionAsync(view, buffer, offset + 3, "Go to Definition");
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                Capture(run, "before-go-to-definition", view);
                definition.Invoke(token);
                if (!VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, modelPath, VSConstants.LOGVIEWID_Code,
                        out _, out _, out var frame) ||
                    editorAdapters?.GetWpfTextView(VsShellUtilities.GetTextView(frame)) is not { } model ||
                    FindDocument(model) is not { } document || !PathsEqual(document.FilePath, modelPath))
                    throw new InvalidOperationException("Go to Definition did not open Views.cs.");
                var selected = model.Selection.StreamSelectionSpan.SnapshotSpan;
                var declaration = model.TextSnapshot.GetText().IndexOf("string Name =>", StringComparison.Ordinal);
                if (declaration < 0 || selected.GetText() != "Name" || selected.Start.Position != declaration + "string ".Length)
                    throw new InvalidOperationException("Go to Definition did not select EditorModel.Name.");
                Write(run, "Navigation.Definition=Views.cs; Property=EditorModel.Name");
                using var rename = await FindActionAsync(model, document.TextBuffer, selected.Start.Position + 1,
                    "Preview XAML rename");
                Write(run, "Navigation.RenamePreviewAvailable=True");
                using var references = await FindActionAsync(model, document.TextBuffer, selected.Start.Position + 1,
                    "Find References in XAML");
                Capture(run, "after-go-to-definition", model);
                var sets = await references.GetActionSetsAsync(token);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                var hits = sets?.SelectMany(set => set.Actions)
                    .Where(action => action.DisplayText.StartsWith("Live.xaml (", StringComparison.Ordinal)).ToArray();
                if (hits is not { Length: 2 })
                    throw new InvalidOperationException($"Expected two typed Name references in Live.xaml, found {hits?.Length ?? 0}.");
                hits[1].Invoke(token);
                var actual = view.Selection.StreamSelectionSpan.SnapshotSpan;
                if (actual.GetText() != "Name" || actual.Start.Position != expressionOffset + 2 ||
                    HashFile(modelPath) != modelHash || HashFile(fixture) != initialHash)
                    throw new InvalidOperationException("Find References did not select the unsaved expression or changed a file.");
                Capture(run, "after-find-references", view);
                Write(run, "Navigation.References=2; SelectedExpression=True; DiskIntact=True");

                // Route the editor commands through MEF on the private test desktop.
                // No keyboard synthesis or global shortcut changes.
                view.Selection.Clear();
                view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, offset + 3));
                var commands = CommandFactory?.GetService(view, buffer)
                    ?? throw new InvalidOperationException("Missing editor command broker.");
                commands.Execute((editor, subject) => new FindReferencesCommandArgs(editor, subject),
                    () => throw new InvalidOperationException("XAML references command was not handled."));
                var paneId = new Guid("d4321124-5297-4b2b-924f-8359382d6242");
                if (ServiceProvider.GlobalProvider.GetService(typeof(SVsOutputWindow)) is not IVsOutputWindow output ||
                    output.GetPane(ref paneId, out var pane) < 0 || pane is null)
                    throw new InvalidOperationException("The XAML references output pane was not created.");
                Write(run, "Navigation.ReferenceCommand=True");
                model.Selection.Clear();
                commands.Execute((editor, subject) => new GoToDefinitionCommandArgs(editor, subject),
                    () => throw new InvalidOperationException("XAML definition command was not handled."));
                if (model.Selection.StreamSelectionSpan.SnapshotSpan != selected)
                    throw new InvalidOperationException("The definition command did not return to EditorModel.Name.");
                Write(run, "Navigation.DefinitionCommand=True");

                // Exercise the installed action on the private desktop without driving a modal dialog.
                // Undo through the native editor so that Visual Studio owns the linked operation.
                var modelBefore = model.TextSnapshot.GetText();
                var xamlBefore = buffer.CurrentSnapshot.GetText();
                const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
                var type = rename.GetType();
                var preview = (Task)type.GetMethod("PreviewRenameAsync", methods)!
                    .Invoke(rename, new object[] { "DisplayName", token })!;
                await preview;
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                var plan = preview.GetType().GetProperty("Result")!.GetValue(preview)!;
                var report = (string)plan.GetType().GetProperty("Preview", methods)!.GetValue(plan)!;
                Write(run, "Navigation.RenamePreview=" + report);
                type.GetMethod("ApplyRename", methods)!.Invoke(rename, new object[] { plan, token });
                if (model.TextSnapshot.GetText() != modelBefore.Replace("string Name =>", "string DisplayName =>") ||
                    buffer.CurrentSnapshot.GetText() != xamlBefore.Replace("  Name}", "  DisplayName}")
                        .Replace("Name.Length", "DisplayName.Length").Replace("Binding Name}", "Binding DisplayName}") ||
                    HashFile(modelPath) != modelHash || HashFile(fixture) != initialHash)
                    throw new InvalidOperationException("The unified rename did not match the preview.");
                var native = (IOleCommandTarget)editorAdapters.GetViewAdapter(model)!;
                var group = VSConstants.GUID_VSStandardCommandSet97;
                ErrorHandler.ThrowOnFailure(native.Exec(ref group, (uint)VSConstants.VSStd97CmdID.Undo, 0, IntPtr.Zero, IntPtr.Zero));
                if (model.TextSnapshot.GetText() != modelBefore || buffer.CurrentSnapshot.GetText() != xamlBefore)
                    throw new InvalidOperationException("A single undo did not restore both original editors.");
                Write(run, "Navigation.RenameApplied=True; OneUndoRestoredBoth=True; DiskIntact=True");

                // The same VS service reloads a clean generated snapshot in an open code view.
                var refresh = type.Assembly.GetType("TypedXaml.Wpf.VisualStudio.XamlDesignerAction")!
                    .GetMethod("RefreshSnapshot", BindingFlags.NonPublic | BindingFlags.Static)!;
                var snapshotPath = Path.Combine(run, "StylePreview.xaml");
                bool Refresh(string label, object? data) => (bool)refresh.Invoke(null, new object?[] {
                    snapshotPath, $"<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Text=\"{label}\"/>", data })!;
                if (!Refresh("Initial", null)) throw new InvalidOperationException("Cannot write the initial snapshot.");
                VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, snapshotPath, VSConstants.LOGVIEWID_Code,
                    out _, out _, out _, out var previewView);
                var docData = new RunningDocumentTable(ServiceProvider.GlobalProvider).FindDocument(snapshotPath);
                var sample = editorAdapters.GetWpfTextView(previewView)!.TextBuffer;
                if (docData is null || !Refresh("Updated", docData) || !sample.CurrentSnapshot.GetText().Contains("Updated"))
                    throw new InvalidOperationException("A clean designer snapshot did not refresh.");
                var saved = HashFile(snapshotPath);
                sample.Insert(0, "<!-- edited -->");
                if (Refresh("Unexpected", docData) || saved != HashFile(snapshotPath))
                    throw new InvalidOperationException("The Designer action overwrote an edited snapshot.");
                undoManagers.GetTextBufferUndoManager(sample).TextBufferUndoHistory.Undo(1);
                Write(run, "Navigation.SnapshotRefreshed=True; DirtySnapshotProtected=True");
                VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, fixture, VSConstants.LOGVIEWID_Code,
                    out _, out _, out _, out _);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Replace(buffer, offset, "  Name", "Name");
                AssertBuffer(initial, "Navigation cleanup");
            }
            if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_PROFILE39") == "1")
                await ObserveProfileNavigationAsync(control: false);
            if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_CONTROL310") == "1")
            {
                await ObserveControlWatchAsync();
                await ObserveProfileNavigationAsync(control: true);
            }
            if (checkEditor311)
                await ObserveDefinitions311Async();
            if (Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_COMPACT") == "1")
            {
                await ObserveDesignerActionAsync(standalone: false);
                await ObserveDesignerActionAsync(standalone: true);
                if (Version.TryParse(Environment.GetEnvironmentVariable("TYPED_XAML_RELEASE_VSIX_VERSION"), out var version) &&
                    version.Major >= 2)
                    await ObserveProjectOptOutAsync();
            }
            Write(run, "Navigation.Passed=True");

            async Task ObserveDefinitions311Async()
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var path = Path.Combine(Path.GetDirectoryName(fixture)!, "Editor311.cs");
                var hash = HashFile(path);
                var commands = CommandFactory?.GetService(view, buffer)
                    ?? throw new InvalidOperationException("Missing editor command broker.");
                var originalCaret = view.Caret.Position.VirtualBufferPosition;
                Replace(buffer, 0, initial, Editor311Page);
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Navigate("#", "LoanEditor", "x:Name=\"", samePage: true);
                    Navigate("tx:Bind ", "ProbeTitle", "string ");
                    Navigate("#LoanEditor.", "DisplayCaption", "string ");
                    Navigate("tx:Handler ", "FindBorrowersAsync", "Task<IEnumerable<Borrower>> ");
                    Navigate("Company.", "CompanyName", "string ");
                }
                finally
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    OpenXaml();
                    view.Selection.Clear();
                    Replace(buffer, 0, buffer.CurrentSnapshot.GetText(), initial);
                    view.Caret.MoveTo(new VirtualSnapshotPoint(new SnapshotPoint(view.TextSnapshot, originalCaret.Position.Position),
                        originalCaret.VirtualSpaces));
                    AssertBuffer(initial, "Editor 3.11 navigation cleanup");
                }
                Write(run, "Navigation.Editor311=True; Auto=ProbeTitle; Name=LoanEditor; Member=DisplayCaption; " +
                    "Handler=FindBorrowersAsync; Display=CompanyName; DiskIntact=True");

                void OpenXaml() => VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, fixture,
                    VSConstants.LOGVIEWID_Code, out _, out _, out _, out _);

                void Navigate(string prefix, string member, string declaration, bool samePage = false)
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    token.ThrowIfCancellationRequested();
                    var start = Editor311Page.IndexOf(prefix + member, StringComparison.Ordinal);
                    if (start < 0) throw new InvalidOperationException("Missing editor reference to " + member);
                    view.Selection.Clear();
                    view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, start + prefix.Length + 1));
                    commands.Execute((editor, subject) => new GoToDefinitionCommandArgs(editor, subject),
                        () => throw new InvalidOperationException("F12 did not handle " + member));
                    var target = view;
                    if (!samePage)
                    {
                        if (!VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, path, VSConstants.LOGVIEWID_Code,
                                out _, out _, out var frame) ||
                            editorAdapters?.GetWpfTextView(VsShellUtilities.GetTextView(frame)) is not { } model ||
                            FindDocument(model) is not { } document || !PathsEqual(document.FilePath, path))
                            throw new InvalidOperationException("F12 did not open Editor311.cs for " + member);
                        target = model;
                    }
                    var selected = target.Selection.StreamSelectionSpan.SnapshotSpan;
                    var expected = target.TextSnapshot.GetText().IndexOf(declaration + member, StringComparison.Ordinal);
                    if (expected < 0 || selected.GetText() != member || selected.Start.Position != expected + declaration.Length ||
                        HashFile(path) != hash)
                        throw new InvalidOperationException("F12 did not select the precise declaration of " + member);
                    AssertBuffer(Editor311Page, "F12 " + member);
                    Write(run, $"Navigation.Editor311.{member}=True; Offset={selected.Start.Position}");
                    if (!samePage) OpenXaml();
                }
            }

            async Task ObserveControlWatchAsync()
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var start = AttributeStart("Text=\"{tx:Bind Name}\"");
                const string attribute = "x:Name=\"StatusLabel\" ";
                var position = start + attribute.IndexOf("StatusLabel", StringComparison.Ordinal) + 1;
                Replace(buffer, start, "", attribute);
                try
                {
                    view.Selection.Clear();
                    view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, position));
                    // Exercise the installed provider without touching the desktop clipboard,
                    // starting a debugger or evaluating any code in an application.
                    using var watch = await FindActionAsync(view, buffer, position, "Copy Watch expression for 'StatusLabel.Text'");
                    if (await watch.GetPreviewAsync(token) is not string preview ||
                        !preview.Contains("global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Describe(this.StatusLabel, global::System.Windows.Controls.TextBlock.TextProperty),nq") ||
                        !preview.Contains("EditorModel.Name"))
                        throw new InvalidOperationException("The control preview did not identify the Watch expression and model.");
                    using var source = await FindActionAsync(view, buffer, position, "Go to Text binding");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    // The previous navigation test selected this same declaration.
                    // A stale or ignored action must not inherit its success.
                    if (VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, modelPath, VSConstants.LOGVIEWID_Code,
                        out _, out _, out var previous))
                        editorAdapters?.GetWpfTextView(VsShellUtilities.GetTextView(previous))?.Selection.Clear();
                    Capture(run, "before-control-watch", view);
                    source.Invoke(token);
                    if (!VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, modelPath, VSConstants.LOGVIEWID_Code,
                            out _, out _, out var frame) ||
                        editorAdapters?.GetWpfTextView(VsShellUtilities.GetTextView(frame)) is not { } model)
                        throw new InvalidOperationException("The control action did not open Views.cs.");
                    var selected = model.Selection.StreamSelectionSpan.SnapshotSpan;
                    if (selected.GetText() != "Name" ||
                        selected.Start.Position != model.TextSnapshot.GetText().IndexOf("string Name =>", StringComparison.Ordinal) + "string ".Length ||
                        HashFile(modelPath) != modelHash)
                        throw new InvalidOperationException("The control action did not select EditorModel.Name.");
                    Capture(run, "after-control-watch", model);
                    VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, fixture, VSConstants.LOGVIEWID_Code,
                        out _, out _, out _, out _);
                }
                finally
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Replace(buffer, start, attribute, "");
                    AssertBuffer(initial, "Control Watch cleanup");
                }
                Write(run, "Navigation.Watch310=True; Preview=True; Model=EditorModel.Name; DiskIntact=True");
            }

            async Task ObserveProfileNavigationAsync(bool control)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var start = AttributeStart("Text=\"{tx:Bind Name}\"");
                var line = buffer.CurrentSnapshot.GetLineFromPosition(start);
                // Stable v2 identity of the fixture's TextBlock.Text site. Hash
                // the complete fixture separately to allow other test edits.
                using var sha = SHA256.Create();
                var hash = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    initial.Replace("\r\n", "\n").Replace('\r', '\n')))).Replace("-", "").ToLowerInvariant();
                var site = $$$"""
                    "file":"Live.xaml","line":{{{line.LineNumber + 1}}},"column":{{{start - line.Start.Position + 1}}},
                    "member":"Name","target":"TextBlock.Text","engine":"direct","documentHash":"{{{hash}}}",
                    "siteId":"8e3e2962b32ca7e739fb93177f6ef8b8ccd70571340e1fccf7533779164bac07"
                    """;
                var kind = control ? "Control" : "Profile";
                var path = Path.Combine(run, control ? "binding-control.json" : "binding-profile.json");
                File.WriteAllText(path, control ? $$$"""
                    {"schemaVersion":1,"kind":"control","control":"TextBlock","name":"","property":"Text",
                     "valueSource":"Local","expression":false,"coerced":false,"animated":false,
                     "enabled":true,"visible":true,"hasError":false,"causes":[],"bindings":[
                      { {{{site}}}, "state":"success","branch":null}]}
                    """ : $$$"""
                    {"schemaVersion":2,"timestampFrequency":1000,"truncated":false,"bindings":[
                      { {{{site}}},
                       "notifications":2,"evaluations":3,"writes":3,"failures":0,"elapsedTicks":20,"transitions":null}],
                     "dispatcher":{"arrivals":0,"merged":0,"deliveries":0,"canceled":0,"posts":0,"waitTicks":0,"waitBuckets":[0,0,0,0,0]}}
                    """);
                var saved = HashFile(path);
                VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, path, VSConstants.LOGVIEWID_Code,
                    out _, out _, out var frame, out var adapter);
                ErrorHandler.ThrowOnFailure(frame.Show());
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                if (editorAdapters?.GetWpfTextView(adapter) is not { } json ||
                    CommandFactory?.GetService(json, json.TextBuffer) is not { } commands)
                    throw new InvalidOperationException($"Missing {kind} editor or command broker.");
                var at = json.TextSnapshot.GetText().IndexOf(control ? "success" : "elapsedTicks", StringComparison.Ordinal);
                Write(run, $"Navigation.{kind}Editor={json.TextBuffer.ContentType.TypeName}; Offset={at}");
                var point = new SnapshotPoint(json.TextSnapshot, at);
                json.Caret.MoveTo(point);
                if (control)
                {
                    var provider = QuickInfoSources.Single(s => s.Metadata.TryGetValue("Name", out var name) &&
                        Equals(name, "Typed XAML control explanation")).Value;
                    using var source = provider.TryCreateQuickInfoSource(json.TextBuffer);
                    var request = new HoverRequest(json, point);
                    var item = await Task.Run(() => source.GetQuickInfoItemAsync(request, token));
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    if (item?.Item is not string detail || !detail.Contains("Name → TextBlock.Text (direct, success)") ||
                        !detail.Contains($"F12 opens Live.xaml({line.LineNumber + 1},{start - line.Start.Position + 1})") ||
                        !item.ApplicableToSpan.GetSpan(json.TextSnapshot).Contains(point))
                        throw new InvalidOperationException("Unexpected control Quick Info or span. " + item?.Item);
                }
                view.Selection.Clear();
                Replace(buffer, initial.Length, "", " ");
                try
                {
                    commands.Execute((editor, subject) => new GoToDefinitionCommandArgs(editor, subject),
                        () => throw new InvalidOperationException($"{kind} F12 did not check the stale measurement."));
                    if (!view.Selection.IsEmpty) throw new InvalidOperationException($"{kind} F12 selected stale XAML.");
                }
                finally { Replace(buffer, initial.Length, " ", ""); }
                commands.Execute((editor, subject) => new GoToDefinitionCommandArgs(editor, subject),
                    () => throw new InvalidOperationException($"{kind} F12 was not handled."));
                var selection = view.Selection.StreamSelectionSpan.SnapshotSpan;
                if (selection.Start.Position != start || selection.GetText() != "Text" || saved != HashFile(path))
                    throw new InvalidOperationException($"{kind} F12 did not select the measured XAML attribute.");
                AssertBuffer(initial, kind + " navigation");
                Write(run, control
                    ? "Navigation.Control310=True; QuickInfo=True; StaleBlocked=True; Attribute=Text; DiskIntact=True"
                    : "Navigation.Profile39=True; StaleBlocked=True; Attribute=Text; DiskIntact=True");
            }

            async Task ObserveDesignerActionAsync(bool standalone)
            {
                string page = "<UserControl x:Class=\"LiveDiagnosticsFixture.Live\">\r\n" +
                    (standalone ? "" :
                    "    <UserControl.Resources>\r\n" +
                    "        <tx:Style TargetType=\"Button\" Padding=\"12,6\" />\r\n" +
                    "    </UserControl.Resources>\r\n") +
                    "    <Grid Rows=\"Auto,*\" Columns=\"120,*\">\r\n" +
                    "        <Button Row=\"1\" Column=\"1\" Content=\"Check out\" />\r\n" +
                    "    </Grid>\r\n</UserControl>";
                var previewPath = Path.Combine(Path.GetDirectoryName(fixture)!, "obj", "wxsg", "designer",
                    "DesignerProbe.preview.xaml");
                var originalHash = HashFile(fixture);
                Replace(buffer, 0, initial, page);
                try
                {
                    using var preview = await FindActionAsync(view, buffer, page.IndexOf(standalone ? "Grid" : "Style", StringComparison.Ordinal),
                        "Preview compact styles");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    preview.Invoke(token);
                    if (!File.Exists(previewPath) || !VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider,
                            previewPath, VSConstants.LOGVIEWID_Designer, out _, out _, out var designer) || designer is null)
                        throw new InvalidOperationException("The Designer Quick Action did not open its generated preview.");
                    var xml = new System.Xml.XmlDocument { XmlResolver = null };
                    xml.Load(previewPath);
                    var ns = new System.Xml.XmlNamespaceManager(xml.NameTable);
                    ns.AddNamespace("w", "http://schemas.microsoft.com/winfx/2006/xaml/presentation");
                    if ((xml.SelectSingleNode("//w:Style/w:Setter[@Property='Padding' and @Value='12,6']", ns) is null) != standalone ||
                        xml.SelectSingleNode("//w:Grid/w:Grid.RowDefinitions/w:RowDefinition[2]", ns) is null ||
                        xml.SelectSingleNode("//w:Grid/w:Grid.ColumnDefinitions/w:ColumnDefinition[@Width='120']", ns) is null ||
                        xml.SelectSingleNode("//w:Grid/w:Button[@Grid.Row='1' and @Grid.Column='1']", ns) is null ||
                        buffer.CurrentSnapshot.GetText() != page || originalHash != HashFile(fixture))
                        throw new InvalidOperationException("The Designer snapshot lost the compact style or layout, or changed the original view.");
                    Write(run, standalone ? "Navigation.StandaloneGrid=True; DiskIntact=True" :
                        "Navigation.DesignerAction=True; GridExpanded=True; StyleExpanded=True; DiskIntact=True");
                }
                finally
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Replace(buffer, 0, page, initial);
                    AssertBuffer(initial, "Designer preview cleanup");
                }
            }

            async Task ObserveProjectOptOutAsync()
            {
                var path = Path.Combine(Path.GetDirectoryName(fixture)!, "DesignerProbe.csproj");
                var saved = HashFile(path);
                var original = File.ReadAllText(path);
                const string setting = "<TypedXamlCompact>true</TypedXamlCompact>";
                if (!original.Contains(setting)) throw new InvalidOperationException("Expected an enabled compact preset.");
                using var menu = await FindActionAsync(view, buffer, initial.IndexOf("UserControl", StringComparison.Ordinal) + 1,
                    "Open DesignerProbe.csproj for compact settings");
                var sets = await menu.GetActionSetsAsync(token);
                using var action = sets?.SelectMany(set => set.Actions).Single(a => a.DisplayText == "Disable the compact preset")
                    ?? throw new InvalidOperationException("The project action has no opt-out.");
                var preview = await action.GetPreviewAsync(token);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                var disabled = setting.Replace("true", "false");
                if (preview is not string text || !text.Contains(disabled) || HashFile(path) != saved)
                    throw new InvalidOperationException("The project preview must show the setting and leave the file untouched.");
                action.Invoke(token);
                if (!VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, path, VSConstants.LOGVIEWID_Code,
                        out _, out _, out var frame) ||
                    editorAdapters?.GetWpfTextView(VsShellUtilities.GetTextView(frame)) is not { } project ||
                    FindDocument(project) is not { } doc || !PathsEqual(doc.FilePath, path) ||
                    doc.TextBuffer.CurrentSnapshot.GetText() != original.Replace(setting, disabled) || saved != HashFile(path))
                    throw new InvalidOperationException("Expected one unsaved project change matching the preview.");
                undoManagers.GetTextBufferUndoManager(doc.TextBuffer).TextBufferUndoHistory.Undo(1);
                if (doc.TextBuffer.CurrentSnapshot.GetText() != original || saved != HashFile(path) || HashFile(fixture) != initialHash)
                    throw new InvalidOperationException("One undo must restore the project and leave both files untouched.");
                VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, fixture, VSConstants.LOGVIEWID_Code,
                    out _, out _, out _, out _);
                Write(run, "Navigation.ProjectOptOut=True; Preview=True; OneUndo=True; DiskIntact=True");
            }

            async Task ObserveEditor38Async()
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                const string viewClass = "x:Class=\"LiveDiagnosticsFixture.Live\"";
                const string root = "<UserControl " + viewClass + "\r\n" +
                    "    xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\r\n" +
                    "    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\r\n" +
                    "    xmlns:local=\"clr-namespace:LiveDiagnosticsFixture\" xmlns:tx=\"urn:typed-xaml\"";
                const string selector = "{tx:Bind Current}";
                const string typed = root + " tx:Scope.DataType=\"local:SwitchModel\">\r\n" +
                    "    <tx:Switch Value=\"" + selector + "\" Exhaustive=\"True\">\r\n" +
                    "        <tx:Case Is=\"Loading\"><TextBlock Text=\"Loading\" /></tx:Case>\r\n" +
                    "    </tx:Switch>\r\n</UserControl>";
                const string untyped = root + ">\r\n    <TextBlock Text=\"{Binding StockName}\" />\r\n</UserControl>";
                try
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(25 + diagnosticSeconds));
                    Replace(buffer, 0, initial, typed);
                    var position = typed.IndexOf(selector, StringComparison.Ordinal);
                    await WaitForDiagnosticAsync("EnumSwitch", "TX0245", "EC_WARNING", PredefinedErrorTypeNames.Warning,
                        position, selector, "Ready, Failed", requireValueInMessage: false);
                    using var cases = await FindActionAsync(view, buffer, position + 2, "Add missing enum cases");
                    var preview = await cases.GetPreviewAsync(token);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    const string ready = "<tx:Case Is=\"Ready\"><Border /></tx:Case>";
                    const string failed = "<tx:Case Is=\"Failed\"><Border /></tx:Case>";
                    if (preview is not TextBlock text || !text.Text.Contains(ready) || !text.Text.Contains(failed))
                        throw new InvalidOperationException("The enum quick action lost its case preview.");
                    AssertBuffer(typed, "Enum case preview");
                    Capture(run, "before-enum-cases", view);
                    cases.Invoke(token);
                    var generated = typed.Replace("    </tx:Switch>",
                        "        " + ready + "\r\n        " + failed + "\r\n    </tx:Switch>");
                    AssertBuffer(generated, "Add missing enum cases");
                    await Dispatcher.Yield(DispatcherPriority.Loaded);
                    Capture(run, "after-enum-cases", view);
                    UndoTo(typed, "Add missing enum cases");
                    Write(run, "Navigation.EnumCases=True; TX0245=True; Preview=True; OneUndo=True; DiskIntact=True");

                    Replace(buffer, 0, typed, untyped);
                    await WaitUntilAsync(view, "clearing TX0245 from the previous view",
                        () => !table.Find(fixture, "TX0245").Any(), timeoutSeconds: diagnosticSeconds);
                    timeout.CancelAfter(TimeSpan.FromSeconds(25));
                    using var choose = await FindActionAsync(view, buffer, untyped.IndexOf(viewClass, StringComparison.Ordinal) + 2,
                        "Type this view");
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    InvokeTypeView(choose, accept: true, selectModel: true);
                    var converted = untyped.Replace(viewClass, viewClass + " tx:Scope.DataType=\"local:EditorModel\"")
                        .Replace("{Binding StockName}", "{Bind StockName, Mode=OneWay}");
                    AssertBuffer(converted, "Choose runtime model");
                    UndoTo(untyped, "Choose runtime model");
                    Write(run, "Navigation.ModelPicker=True; Confirmed=True; OneUndo=True; DiskIntact=True");
                }
                finally
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Replace(buffer, 0, buffer.CurrentSnapshot.GetText(), initial);
                    AssertBuffer(initial, "Editor 3.8 cleanup");
                }
            }

            void InvokeTypeView(ISuggestedAction action, bool accept, bool selectModel = false)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                // The modal dispatcher pumps WPF messages inside Invoke. Match only our
                // deployed action's own dialog in the disposable Live.xaml process.
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                Exception? failure = null;
                var invoked = false;
                System.Windows.Window? picker = null;
                timer.Tick += (_, _) =>
                {
                    var dialog = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>()
                        .FirstOrDefault(w => w.IsVisible && w.IsLoaded && w.GetType().Assembly == release &&
                            w.GetType().DeclaringType == action.GetType() && w.Title == "Type this view — Live.xaml");
                    if (dialog is null) return;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (invoked) return;
                        var panel = (DockPanel)dialog.Content;
                        if (selectModel && panel.Children.OfType<ListBox>().SingleOrDefault() is { } models)
                        {
                            if (ReferenceEquals(picker, dialog)) return;
                            var review = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
                            if (picker is not null || models.SelectedIndex != -1 || review.IsEnabled)
                                throw new InvalidOperationException("Expected an unselected runtime model picker.");
                            picker = dialog;
                            models.SelectedItem = models.Items.OfType<string>().Single(name => name == "LiveDiagnosticsFixture.EditorModel");
                            if (!review.IsEnabled) throw new InvalidOperationException("The selected runtime model did not enable preview.");
                            Capture(run, "type-view-model-picker", dialog, "Runtime model picker");
                            ((IInvokeProvider)new ButtonAutomationPeer(review)).Invoke();
                            return;
                        }
                        if (selectModel && picker is null)
                            throw new InvalidOperationException("A view with no model must open the picker before confirmation.");
                        var confirm = panel.Children.OfType<CheckBox>().Single();
                        var buttons = panel.Children.OfType<DockPanel>().Single().Children.OfType<Button>();
                        var apply = buttons.Single(b => b.IsDefault);
                        if (confirm.Content is not TextBlock { Text: "I confirm the runtime DataContext is LiveDiagnosticsFixture.EditorModel." }
                            || confirm.IsChecked != false || apply.IsEnabled)
                            throw new InvalidOperationException("Expected the fixture model and a disabled Apply button.");
                        if (accept)
                        {
                            Capture(run, selectModel ? "type-view-picked-confirmation" : "type-view-confirmation", dialog, "Type this view dialog");
                            ((IToggleProvider)new CheckBoxAutomationPeer(confirm)).Toggle();
                            if (!apply.IsEnabled) throw new InvalidOperationException("Confirmation did not enable Apply.");
                        }
                        var button = accept ? apply : buttons.Single(b => b.IsCancel);
                        invoked = true;
                        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        timer.Stop();
                        dialog.Close();
                    }
                };
                timer.Start();
                try { action.Invoke(token); }
                finally { timer.Stop(); }
                if (failure is not null || !invoked)
                    throw new InvalidOperationException("The Type this view dialog did not complete.", failure);
            }

            async Task<ISuggestedAction> FindActionAsync(IWpfTextView editor, ITextBuffer subject, int position, string label)
            {
                while (true)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    var product = broker.GetSuggestedActionsSources(editor, subject).OfType<IAsyncSuggestedActionsSource>()
                        .SingleOrDefault(candidate => ReferenceEquals(candidate.GetType().Assembly, release));
                    if (product is not null)
                    {
                        var collector = new ActionCollector();
                        await product.GetSuggestedActionsAsync(codeFixCategory, new SnapshotSpan(subject.CurrentSnapshot, position, 0),
                            ImmutableArray.Create<ISuggestedActionSetCollector>(collector), token);
                        var action = collector.Sets.SelectMany(set => set.Actions)
                            .SingleOrDefault(item => item.DisplayText.StartsWith(label, StringComparison.Ordinal));
                        if (action is not null) return action;
                    }
                    await Task.Delay(250, token);
                }
            }
        }

        async Task ObserveCommandParameterAsync(string scenario, string extension, string operand, string actualType, string captureName, string repairWitness)
        {
            const string valid = "x:Static Visibility.Visible";
            var invalid = extension + operand;
            const string prefix = "<Button tx:Scope.DataType=\"local:CommandProbeModel\" Command=\"{tx:Bind SetVisibility}\" CommandParameter=\"{";
            const string suffix = "}\" />";
            var offset = AttributeStart("</StackPanel>");
            var brokenButton = prefix + invalid + suffix;
            var repairedButton = prefix + valid + suffix;
            var exactSpan = false;
            try
            {
                Replace(buffer, offset, "", brokenButton);
                await WaitUntilAsync(view, scenario + ": Error List row and editor underline", () =>
                {
                    var snapshot = buffer.CurrentSnapshot;
                    var rows = table.Find(fixture, CommandParameterCode).ToArray();
                    var marks = GetDiagnosticTags(tags, snapshot).Where(tag => IsCommandParameterTag(tag.Tooltip)).ToArray();
                    if (rows.Length != 1 || marks.Length != 1) return false;
                    var row = rows[0];
                    var tag = marks[0];
                    var line = tag.Span.Start.GetContainingLine();
                    if (row.Severity != "EC_ERROR" || row.Line != line.LineNumber || row.Column != tag.Span.Start - line.Start ||
                        row.HelpLink != DiagnosticHelp + "tx0225" ||
                        row.Message.IndexOf("'" + actualType + "'", StringComparison.Ordinal) < 0 ||
                        row.Message.IndexOf("expecting 'System.Windows.Visibility'", StringComparison.Ordinal) < 0 ||
                        tag.Type != PredefinedErrorTypeNames.OtherError || !MatchesDiagnostic(tag.Tooltip, CommandParameterCode, row.Message))
                        return false;
                    exactSpan = tag.Span.Start.Position == offset + prefix.Length + extension.Length && tag.Span.GetText() == operand;
                    Write(run, $"{scenario}.Typo.Code={CommandParameterCode}; Line={row.Line + 1}; Column={row.Column + 1}; Text={tag.Span.GetText()}; Severity={row.Severity}; Tag={tag.Type}; HelpLink={row.HelpLink}; Message={row.Message}");
                    return true;
                }, timeoutSeconds: diagnosticSeconds);
                AssertBuffer(initial.Insert(offset, brokenButton), "Command parameter type error");
                Capture(run, captureName, view);

                using (var edit = buffer.CreateEdit())
                {
                    if (!edit.Replace(offset + prefix.Length, invalid.Length, valid) ||
                        !edit.Replace(barrierOffset, stockMember.Length, repairWitness))
                        throw new InvalidOperationException("The fixture buffer refused the command parameter recovery edit.");
                    edit.Apply();
                }
                await WaitForDiagnosticAsync(scenario + ".Reanalysis", OrdinaryDiagnosticCode, "EC_WARNING",
                    PredefinedErrorTypeNames.Warning, barrierOffset, repairWitness, "is not an instance property");
                if (table.Find(fixture, CommandParameterCode).Any() ||
                    GetDiagnosticTags(tags, buffer.CurrentSnapshot).Any(tag => IsCommandParameterTag(tag.Tooltip)))
                    throw new InvalidOperationException("The command parameter error survived reanalysis.");
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                RestoreTypo(offset, brokenButton, "");
                RestoreTypo(offset, repairedButton, "");
                RestoreTypo(barrierOffset, repairWitness, stockMember);
            }

            await WaitForClearAsync("command parameter: restored original buffer and cleared diagnostics");
            AssertBuffer(initial, "Command parameter cleanup");
            Write(run, scenario + ".Repair.RowCleared=True; TagCleared=True; BufferRestored=True; DiskIntact=True; ReanalysisVerified=True");
            if (!exactSpan) throw new InvalidOperationException("TX0225 must underline the authored command parameter operand: " + operand);
        }

        async Task ObserveResourceKeyAsync(string scenario, string attribute, string capture)
        {
            const string validKey = "SafeBrush";
            const string invalidKey = "Accent";
            var keyOffset = AttributeStart(attribute) + attribute.IndexOf(validKey, StringComparison.Ordinal);
            try
            {
                Replace(buffer, keyOffset, validKey, invalidKey);
                await WaitForDiagnosticAsync(scenario, ResourceTypeDiagnosticCode, "EC_ERROR", PredefinedErrorTypeNames.OtherError,
                    keyOffset, invalidKey, ResourceTypeMessage);
                AssertBuffer(initial.Remove(keyOffset, validKey.Length).Insert(keyOffset, invalidKey), "Resource key type error");
                Capture(run, capture, view);

                // The binding warning proves that the analyzer processed the repaired resource in the same snapshot.
                var currentBarrierOffset = keyOffset < barrierOffset
                    ? barrierOffset + invalidKey.Length - validKey.Length
                    : barrierOffset;
                using (var edit = buffer.CreateEdit())
                {
                    if (!edit.Replace(keyOffset, invalidKey.Length, validKey) ||
                        !edit.Replace(currentBarrierOffset, stockMember.Length, barrierTypo))
                        throw new InvalidOperationException("The fixture buffer refused the resource key recovery edit.");
                    edit.Apply();
                }
                await WaitForDiagnosticAsync(scenario + ".Reanalysis", OrdinaryDiagnosticCode, "EC_WARNING",
                    PredefinedErrorTypeNames.Warning, barrierOffset, barrierTypo, "is not an instance property");
                if (table.Find(fixture, ResourceTypeDiagnosticCode).Any() ||
                    GetDiagnosticTags(tags, buffer.CurrentSnapshot).Any(tag => IsResourceTypeTag(tag.Tooltip)))
                    throw new InvalidOperationException("The resource type diagnostic survived reanalysis.");
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                RestoreTypo(keyOffset, invalidKey, validKey);
                RestoreTypo(barrierOffset, barrierTypo, stockMember);
            }

            await WaitForClearAsync(scenario + ": cleared TX0227 row and underline");
            AssertBuffer(initial, "Resource key cleanup");
            Write(run, scenario + ".Repair.RowCleared=True; TagCleared=True; BufferRestored=True; DiskIntact=True; ReanalysisVerified=True");
        }

        async Task ObserveMigrationAsync(string scenario, string member, string before, string after)
        {
            var start = AttributeStart(before);
            var memberOffset = start + before.IndexOf(member, StringComparison.Ordinal);
            await ApplyQuickActionAsync(memberOffset, "Convert to {Bind}",
                initial.Remove(start, before.Length).Insert(start, after), scenario);
            await WaitForClearAsync(scenario + ": clean migrated binding");
            UndoTo(initial, scenario);
            Write(run, $"{scenario}.QuickAction.Applied=True; EditorClean=True; OneUndoRestoredBinding=True; DiskIntact=True");
        }

        async Task<bool> CheckCompletionAsync(string scenario, string expression, string expectedItem,
            string property = "Text", string? commitPrefix = null, string? element = null, bool import = false, bool wholeView = false,
            int? commitStart = null, string? rejectedItem = null)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var completion = completionBroker ?? throw new InvalidOperationException("The editor did not supply ICompletionBroker.");
            var commandTarget = editorAdapters?.GetViewAdapter(view) as IOleCommandTarget ??
                throw new InvalidOperationException("The private XAML view did not supply IOleCommandTarget.");
            var originalCaret = view.Caret.Position.VirtualBufferPosition;
            var original = wholeView ? initial : element is null ? stock : "<TextBlock " + stock + " />";
            var offset = AttributeStart(original);
            var replacement = element ?? $"{property}=\"{expression}\"";
            var triggerOffset = commitPrefix is null ? replacement.Length - 2 :
                (commitStart ?? replacement.IndexOf(commitPrefix, StringComparison.Ordinal)) + commitPrefix.Length;
            var pending = initial.Remove(offset, original.Length).Insert(offset, replacement);
            if (import)
            {
                const string declaration = "xmlns:tx=\"urn:typed-xaml\" ";
                var declarationStart = AttributeStart(declaration);
                pending = pending.Remove(declarationStart, declaration.Length);
                offset -= declaration.Length;
                Replace(buffer, 0, initial, pending);
            }
            else Replace(buffer, offset, original, replacement);
            var commandResult = VSConstants.E_FAIL;
            try
            {
                await Task.Delay(400);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var trigger = new SnapshotPoint(buffer.CurrentSnapshot, offset + triggerOffset);
                var viewPoint = trigger.Snapshot == view.TextSnapshot ? trigger :
                    view.BufferGraph.MapUpToSnapshot(trigger, PointTrackingMode.Positive, PositionAffinity.Successor, view.TextSnapshot) ??
                    throw new InvalidOperationException("Unable to map the authored completion position to the private editor view.");
                view.Caret.MoveTo(viewPoint);
                // The hosted editor can show only six lines. Give the popup a visible anchor.
                view.Caret.EnsureVisible();
                await view.VisualElement.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                completion.DismissAllSessions(view);
                var commandGroup = VSConstants.VSStd2K;
                int RequestCompletion() => commandTarget.Exec(ref commandGroup, (uint)VSConstants.VSStd2KCmdID.SHOWMEMBERLIST,
                    (uint)OLECMDEXECOPT.OLECMDEXECOPT_DODEFAULT, IntPtr.Zero, IntPtr.Zero);
                commandResult = RequestCompletion();

                if (commitPrefix is not null)
                {
                    if (commandResult != VSConstants.S_OK) return false;
                    ICompletionSession? memberSession = null;
                    var lastSession = "";
                    await WaitUntilAsync(view, $"{scenario}: typed binding members in List Members", () =>
                    {
                        memberSession = completion.GetSessions(view).FirstOrDefault(session => !session.IsDismissed &&
                            session.SelectedCompletionSet?.Moniker == "TypedXamlMembers");
                        if (memberSession is not null) return true;
                        var state = $"Caret={view.Caret.Position.BufferPosition == viewPoint}; Sessions=" +
                            string.Join(",", completion.GetSessions(view).Select(item => item.SelectedCompletionSet?.Moniker));
                        if (state != lastSession)
                        {
                            Write(run, $"Completion.{scenario}.Waiting; {state}");
                            lastSession = state;
                        }
                        return false;
                    });
                    var set = memberSession!.SelectedCompletionSet;
                    var span = set.ApplicableTo.GetSpan(buffer.CurrentSnapshot);
                    var segment = triggerOffset - commitPrefix.Length;
                    if (span.Start.Position != offset + segment || span.GetText() != commitPrefix)
                        throw new InvalidOperationException("Typed member completion selected an unexpected path segment.");
                    var member = set.Completions.Single(item => item.InsertionText == expectedItem);
                    if (rejectedItem is not null && set.Completions.Any(item => item.InsertionText == rejectedItem))
                        throw new InvalidOperationException(scenario + " incorrectly offered " + rejectedItem);
                    set.SelectionStatus = new CompletionSelectionStatus(member, true, true);
                    var tabResult = commandTarget.Exec(ref commandGroup, (uint)VSConstants.VSStd2KCmdID.TAB,
                        (uint)OLECMDEXECOPT.OLECMDEXECOPT_DODEFAULT, IntPtr.Zero, IntPtr.Zero);
                    if (tabResult != VSConstants.S_OK) return false;
                    var completedBinding = replacement.Remove(segment, span.Length).Insert(segment, expectedItem);
                    var expected = pending.Remove(offset, replacement.Length).Insert(offset, completedBinding);
                    if (import)
                        expected = expected.Insert("<UserControl".Length, " xmlns:tx=\"urn:typed-xaml\"");
                    AssertBuffer(expected, scenario);
                    if (import) UndoTo(pending, scenario);
                    Write(run, $"Completion.{scenario}=True; TabCommitted={expectedItem}; ImportUndo={import}; DiskIntact=True");
                    return true;
                }

                // Keep the same session while the XAML language service populates its candidates.
                var elapsed = Stopwatch.StartNew();
                var nextRequest = TimeSpan.FromMilliseconds(500);
                var requests = 1;
                string[] candidates = Array.Empty<string>();
                do
                {
                    await Task.Delay(100);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (view.IsClosed) throw new InvalidOperationException("The disposable fixture editor closed.");
                    var sessions = completion.GetSessions(view).Where(session => !session.IsDismissed).ToArray();
                    if (sessions.Length == 0)
                    {
                        if (elapsed.Elapsed >= nextRequest)
                        {
                            commandResult = RequestCompletion();
                            requests++;
                            nextRequest = elapsed.Elapsed + TimeSpan.FromMilliseconds(500);
                        }
                        continue;
                    }

                    candidates = sessions.SelectMany(session => session.CompletionSets).SelectMany(set => set.Completions)
                        .SelectMany(item => new[] { item.InsertionText, item.DisplayText })
                        .Where(item => !string.IsNullOrWhiteSpace(item)).Distinct(StringComparer.Ordinal).ToArray();
                    var match = candidates.FirstOrDefault(MatchesExpectedItem);
                    if (commandResult == VSConstants.S_OK && match is not null)
                    {
                        Write(run, $"Completion.{scenario}=True; Candidate={match}; CommandHRESULT=0x{commandResult:X8}; " +
                            $"Markup={expression}; Requests={requests}; WaitMs={elapsed.ElapsedMilliseconds}");
                        return true;
                    }
                } while (elapsed.Elapsed < TimeSpan.FromSeconds(3));

                var observed = string.Join(", ", candidates.Take(25));
                Write(run, $"Completion.{scenario}=False; Markup={expression}; Expected={expectedItem}; " +
                    $"CommandHRESULT=0x{commandResult:X8}; Requests={requests}; WaitMs={elapsed.ElapsedMilliseconds}; observed {candidates.Length} candidates: {observed}");
                return false;
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                foreach (var session in completion.GetSessions(view).Where(session => !session.IsDismissed).ToArray())
                    session.Dismiss();
                if (commitPrefix is null)
                    Replace(buffer, offset, replacement, original);
                else
                    Replace(buffer, 0, buffer.CurrentSnapshot.GetText(), initial);
                AssertBuffer(initial, $"Completion.{scenario}");
                var restored = new VirtualSnapshotPoint(new SnapshotPoint(view.TextSnapshot, originalCaret.Position.Position),
                    originalCaret.VirtualSpaces);
                view.Caret.MoveTo(restored);
                if (!view.Caret.Position.VirtualBufferPosition.Equals(restored))
                    throw new InvalidOperationException($"Completion.{scenario} did not restore the original private editor caret.");
            }

            bool MatchesExpectedItem(string item)
            {
                var name = item.Trim().TrimEnd('=');
                if (name.StartsWith("tx:", StringComparison.Ordinal))
                    name = name.Substring(3);
                return name == expectedItem || name == expectedItem + "Extension";
            }
        }

        int AttributeStart(string attribute)
        {
            var start = initial.IndexOf(attribute, StringComparison.Ordinal);
            if (start < 0 || initial.IndexOf(attribute, start + attribute.Length, StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException($"Expected one exact {attribute} attribute in the fixture.");
            return start;
        }

        void AssertBuffer(string expected, string scenario)
        {
            if (buffer.CurrentSnapshot.GetText() != expected || HashFile(fixture) != initialHash)
                throw new InvalidOperationException($"{scenario}: the unsaved buffer or on-disk file is not as expected.");
        }

        void UndoTo(string expected, string scenario)
        {
            var undo = undoManagers.GetTextBufferUndoManager(buffer).TextBufferUndoHistory;
            if (!undo.CanUndo) throw new InvalidOperationException($"{scenario}: Quick Action did not create an undo step.");
            undo.Undo(1);
            AssertBuffer(expected, scenario + " undo");
        }

        void RestoreTypo(int offset, string typo, string member)
        {
            var snapshot = buffer.CurrentSnapshot;
            if (offset + typo.Length <= snapshot.Length && snapshot.GetText(offset, typo.Length) == typo)
                Replace(buffer, offset, typo, member);
        }

        async Task ObserveReplacementAsync(string option)
        {
            const string original = "<TextBlock Text=\"{Binding StockName}\" />";
            const string value = "Maybe";
            var invalid = "<CheckBox><CheckBox.IsChecked><PriorityBinding><tx:Bind Path=\"Name\"\n" +
                " Mode=\"OneWay\" " + option + "=\"" + value + "\" />" +
                "</PriorityBinding></CheckBox.IsChecked></CheckBox>";
            var start = AttributeStart(original);
            var valueStart = start + invalid.IndexOf(value, StringComparison.Ordinal);
            try
            {
                Replace(buffer, start, original, invalid);
                await WaitForDiagnosticAsync(option, DiagnosticCode, "EC_ERROR", PredefinedErrorTypeNames.OtherError,
                    valueStart, value, option + " cannot be converted", requireValueInMessage: false);
                AssertBuffer(initial.Remove(start, original.Length).Insert(start, invalid), option + " diagnostic");
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                RestoreTypo(start, invalid, original);
            }

            await WaitForClearAsync(option + ": cleared TX0215 row and underline");
            AssertBuffer(initial, option + " cleanup");
            Write(run, option + ".Repair.RowCleared=True; TagCleared=True; BufferRestored=True; DiskIntact=True");
        }

        async Task WaitForClearAsync(string phase)
        {
            var time = Stopwatch.StartNew();
            string? pending = null;
            try
            {
                await WaitUntilAsync(view, phase, () =>
                {
                    pending = PendingDiagnostic(table, fixture, tags, buffer.CurrentSnapshot);
                    return pending is null;
                }, timeoutSeconds: diagnosticSeconds);
            }
            catch (TimeoutException)
            {
                Write(run, $"Diagnostic.Timeout={phase}; WaitMs={time.ElapsedMilliseconds}; Pending={pending}");
                throw;
            }
            if (time.Elapsed >= TimeSpan.FromSeconds(DefaultWaitSeconds))
                Write(run, $"Diagnostic.Cleared={phase}; WaitMs={time.ElapsedMilliseconds}");
        }

        async Task WaitForDiagnosticAsync(string scenario, string code, string severity, string tagType,
            int offset, string typo, string messagePart, bool requireValueInMessage = true, int pollMilliseconds = 250)
        {
            var expectedHelpLink = DiagnosticHelp + code.ToLowerInvariant();
            await WaitUntilAsync(view, $"{scenario}: {code} row and exact {typo} underline", () =>
            {
                var snapshot = buffer.CurrentSnapshot;
                var line = snapshot.GetLineFromPosition(offset);
                var column = offset - line.Start.Position;
                var row = table.Find(fixture, code).FirstOrDefault(candidate =>
                    candidate.Line == line.LineNumber && candidate.Column == column && candidate.Severity == severity &&
                    (!requireValueInMessage || candidate.Message.IndexOf("'" + typo + "'", StringComparison.Ordinal) >= 0) &&
                    candidate.Message.IndexOf(messagePart, StringComparison.Ordinal) >= 0);
                if (row is null || !GetDiagnosticTags(tags, snapshot).Any(tag =>
                    string.Equals(tag.Type, tagType, StringComparison.OrdinalIgnoreCase) &&
                    tag.Span.Start.Position == offset && tag.Span.Length == typo.Length &&
                    tag.Span.GetText() == typo && MatchesDiagnostic(tag.Tooltip, code, row.Message)))
                    return false;

                if (!string.Equals(row.HelpLink, expectedHelpLink, StringComparison.Ordinal))
                    throw new InvalidOperationException($"{scenario}: {code} Error List help link was '{row.HelpLink}', expected '{expectedHelpLink}'.");

                Write(run, $"{scenario}.Typo.Code={code}; Line={line.LineNumber + 1}; Column={column + 1}; Span=[{offset}..{offset + typo.Length}); Text={typo}; Severity={severity}; Tag={tagType}; HelpLink={row.HelpLink}; Message={row.Message}");
                return true;
            }, pollMilliseconds, diagnosticSeconds);
        }

        async Task ObserveModelRenameAsync()
        {
            const string scenario = "ViewModelRename";
            const string originalName = "Name";
            const string renamed = "RenamedTitle";
            const string declaration = "public string Name =>";
            const string projectName = "DesignerProbe.csproj";
            var fixtureDirectory = Path.GetDirectoryName(fixture)!;
            var modelPath = Path.Combine(fixtureDirectory, "Views.cs");
            var modelHash = HashFile(modelPath);
            var xamlSnapshot = buffer.CurrentSnapshot;

            var solution = (IVsSolution?)Package.GetGlobalService(typeof(SVsSolution))
                ?? throw new InvalidOperationException($"{scenario}: no Visual Studio solution service.");
            ErrorHandler.ThrowOnFailure(solution.GetProjectOfUniqueName(projectName, out var hierarchy));
            if (hierarchy is not IVsProject project ||
                project.GetMkDocument(VSConstants.VSITEMID_ROOT, out var projectPath) < 0 ||
                !PathsEqual(projectPath, Path.Combine(fixtureDirectory, projectName)) ||
                project.IsDocumentInProject(modelPath, out var found, new VSDOCUMENTPRIORITY[1], out var itemId) < 0 ||
                found == 0 || itemId == VSConstants.VSITEMID_NIL)
                throw new InvalidOperationException($"{scenario}: {projectName} does not own the fixture C# document.");

            var adapters = editorAdapters ?? throw new InvalidOperationException($"{scenario}: no Visual Studio editor adapters.");
            var manager = (IVsInvisibleEditorManager?)Package.GetGlobalService(typeof(SVsInvisibleEditorManager))
                ?? throw new InvalidOperationException($"{scenario}: no Visual Studio invisible editor manager.");
            ErrorHandler.ThrowOnFailure(manager.RegisterInvisibleEditor(modelPath, project, 0, null, out var invisibleEditor));
            try
            {
                var textLinesId = typeof(IVsTextLines).GUID;
                ErrorHandler.ThrowOnFailure(invisibleEditor.GetDocData(0, ref textLinesId, out var documentData));
                ITextBuffer model;
                IOleUndoManager nativeUndo;
                try
                {
                    var textLines = (IVsTextLines)Marshal.GetObjectForIUnknown(documentData);
                    ErrorHandler.ThrowOnFailure(textLines.GetUndoManager(out nativeUndo));
                    model = adapters.GetDocumentBuffer(textLines)
                        ?? throw new InvalidOperationException($"{scenario}: no C# text buffer.");
                }
                finally
                {
                    Marshal.Release(documentData);
                }

                if (!documents.TryGetTextDocument(model, out var modelDocument) || !PathsEqual(modelDocument.FilePath, modelPath))
                    throw new InvalidOperationException($"{scenario}: the buffer does not own the fixture's C# document.");
                var before = model.CurrentSnapshot.GetText();
                var declarationStart = before.IndexOf(declaration, StringComparison.Ordinal);
                if (declarationStart < 0 || before.IndexOf(declaration, declarationStart + declaration.Length, StringComparison.Ordinal) >= 0)
                    throw new InvalidOperationException($"{scenario}: the fixture does not have one exact property declaration.");
                var modelOffset = declarationStart + "public string ".Length;
                var xamlOffset = AttributeStart("Text=\"{tx:Bind Name}\"") + "Text=\"{tx:Bind ".Length;
                var expectedRenamed = before.Remove(modelOffset, originalName.Length).Insert(modelOffset, renamed);
                var undo = undoManagers.GetTextBufferUndoManager(model).TextBufferUndoHistory;

                var renameLabel = "Rename fixture ViewModel property " + Guid.NewGuid().ToString("N");

                using (var edit = undo.CreateTransaction(renameLabel))
                {
                    Replace(model, modelOffset, originalName, renamed);
                    edit.Complete();
                }

                try
                {
                    await WaitForDiagnosticAsync(scenario, DiagnosticCode, "EC_ERROR", PredefinedErrorTypeNames.OtherError,
                        xamlOffset, originalName, "EditorModel");
                    VerifyUnchangedFiles(expectedRenamed);
                }
                catch (TimeoutException)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    var snapshot = buffer.CurrentSnapshot;
                    var rows = table.Find(fixture, DiagnosticCode).ToArray();
                    Write(run, $"{scenario}.Timeout.Code={DiagnosticCode}; RenamedBuffer={model.CurrentSnapshot.GetText() == expectedRenamed}; " +
                        $"XamlSnapshotUnchanged={ReferenceEquals(snapshot, xamlSnapshot)}; Rows={rows.Length}");
                    foreach (var row in rows)
                        Write(run, $"{scenario}.Timeout.Row.Line={row.Line + 1}; Column={row.Column + 1}; Severity={row.Severity}; HelpLink={row.HelpLink}; Message={row.Message}");
                    try
                    {
                        var marks = GetDiagnosticTags(tags, snapshot, includeAllTypes: true).Where(tag =>
                            (tag.Span.Start.Position < xamlOffset + originalName.Length && tag.Span.End.Position > xamlOffset) ||
                            tag.Tooltip.IndexOf(DiagnosticCode, StringComparison.Ordinal) >= 0 ||
                            tag.Tooltip.IndexOf("Compiled binding:", StringComparison.Ordinal) >= 0).ToArray();
                        Write(run, $"{scenario}.Timeout.Tags={marks.Length}");
                        foreach (var tag in marks)
                            Write(run, $"{scenario}.Timeout.Tag.Span=[{tag.Span.Start.Position}..{tag.Span.End.Position}); " +
                                $"Text={tag.Span.GetText()}; Type={tag.Type}; Tooltip={tag.Tooltip}");
                    }
                    catch (Exception error)
                    {
                        Write(run, $"{scenario}.Timeout.TagEvidenceError={error}");
                    }
                    throw;
                }
                finally
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    // The native C# editor does not expose LastUndoTransaction on its managed history.
                    // Compare its current top-level description to this probe's unique transaction label.
                    nativeUndo.GetLastUndoDescription(out var nextUndo);
                    if (!undo.CanUndo || !string.Equals(nextUndo, renameLabel, StringComparison.Ordinal))
                        throw new InvalidOperationException($"{scenario}: the probe's C# rename is no longer the next undo step.");
                    undo.Undo(1);
                    VerifyUnchangedFiles(before);
                }

                await WaitForClearAsync($"{scenario}: C# undo cleared TX0215");
                VerifyUnchangedFiles(before);
                Write(run, $"{scenario}.UnsavedCSharpRename=True; XamlSnapshotUnchanged=True; OwnedUndoTransaction=True; DiagnosticClearedByOneUndo=True; DiskIntact=True");

                void VerifyUnchangedFiles(string expectedCSharp)
                {
                    if (!ReferenceEquals(buffer.CurrentSnapshot, xamlSnapshot) ||
                        model.CurrentSnapshot.GetText() != expectedCSharp ||
                        HashFile(fixture) != initialHash || HashFile(modelPath) != modelHash)
                        throw new InvalidOperationException($"{scenario}: the C# snapshot, unchanged XAML snapshot, or on-disk source did not match.");
                }
            }
            finally
            {
                Marshal.ReleaseComObject(invisibleEditor);
            }
        }

        async Task ObserveOrdinaryQuickActionAsync()
        {
            const string scenario = "OrdinaryBindingOptions";
            const string attribute = "Text=\"{Binding Path=StockName, Mode=OneWay, StringFormat='{}{0}'}\"";
            const string member = "StockName";
            const string typo = "StocckName";
            const string witnessAttribute = "Tag=\"{Binding Name}\"";
            const string witnessMember = "Name";
            const string witnessTypo = "Naem";
            var offset = AttributeStart(attribute) + attribute.IndexOf(member, StringComparison.Ordinal);
            var witnessOffset = AttributeStart(witnessAttribute) + witnessAttribute.IndexOf(witnessMember, StringComparison.Ordinal);
            var brokenWitnessOffset = witnessOffset + typo.Length - member.Length;
            var repaired = initial.Remove(witnessOffset, witnessMember.Length).Insert(witnessOffset, witnessTypo);
            var broken = repaired.Remove(offset, member.Length).Insert(offset, typo);

            try
            {
                Replace(buffer, offset, member, typo);
                Replace(buffer, brokenWitnessOffset, witnessMember, witnessTypo);
                AssertBuffer(broken, scenario);
                await WaitForOrdinaryWarningAsync(scenario, offset, typo);
                await WaitForOrdinaryWarningAsync(scenario + ".InitialWitness", brokenWitnessOffset, witnessTypo);
                Capture(run, "after-unsaved-typo-" + scenario, view);

                await ApplyQuickActionAsync(offset, "Replace binding property with '" + member + "'", repaired, scenario);

                // The witness lies after the edit on the same line. Its original Error List column
                // cannot match this assertion until the editor analyzes the repaired snapshot.
                await WaitForOrdinaryWarningAsync(scenario + ".ReanalysisWitness", witnessOffset, witnessTypo);
                var snapshot = buffer.CurrentSnapshot;
                var line = snapshot.GetLineFromPosition(offset);
                var column = offset - line.Start.Position;
                if (table.Find(fixture, OrdinaryDiagnosticCode).Any(row => row.Line == line.LineNumber && row.Column == column) ||
                    GetDiagnosticTags(tags, snapshot).Any(tag => tag.Span.Start.Position == offset))
                    throw new InvalidOperationException($"{scenario}: the original warning survived reanalysis.");

                Capture(run, "after-ordinary-binding-quick-action", view);
                UndoTo(broken, scenario);
                Write(run, $"{scenario}.QuickAction.Applied=True; DiagnosticCleared=True; OneUndoRestoredTypo=True; DiskIntact=True");
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                RestoreTypo(offset, typo, member);
                RestoreTypo(witnessOffset, witnessTypo, witnessMember);
            }

            await WaitForClearAsync($"{scenario}: cleared TX0210 rows and underlines");
            AssertBuffer(initial, scenario + " cleanup");

            Task WaitForOrdinaryWarningAsync(string phase, int position, string name) =>
                WaitForDiagnosticAsync(phase, OrdinaryDiagnosticCode, "EC_WARNING", PredefinedErrorTypeNames.Warning,
                    position, name, "is not an instance property");
        }

        async Task ObserveTypoAsync(string scenario, string attribute, string member, string typo)
        {
            var offset = AttributeStart(attribute) + attribute.IndexOf("tx:Bind ", StringComparison.Ordinal) + "tx:Bind ".Length;
            try
            {
                Replace(buffer, offset, member, typo);
                await WaitForDiagnosticAsync(scenario, DiagnosticCode, "EC_ERROR", PredefinedErrorTypeNames.OtherError,
                    offset, typo, "'" + member + "'");
                Capture(run, scenario == "Root" ? "after-unsaved-typo" : "after-unsaved-typo-" + scenario, view);

                var broken = buffer.CurrentSnapshot.GetText();
                await ApplyQuickActionAsync(offset, "Replace binding property with '" + member + "'", initial, scenario);

                await WaitForClearAsync($"{scenario}: Quick Action cleared TX0215");
                UndoTo(broken, scenario);

                Write(run, $"{scenario}.QuickAction.Applied=True; DiagnosticCleared=True; OneUndoRestoredTypo=True; DiskIntact=True");
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                RestoreTypo(offset, typo, member);
            }

            await WaitForClearAsync($"{scenario}: cleared TX0215 row and underline");
            AssertBuffer(initial, scenario + " cleanup");

            Write(run, $"{scenario}.Repair.RowCleared=True; TagCleared=True; BufferRestored=True; DiskIntact=True");
        }

        async Task ApplyQuickActionAsync(int offset, string actionLabel, string expected, string scenario)
        {
            var time = Stopwatch.StartNew();
            var deadline = TimeSpan.FromSeconds(diagnosticSeconds);
            using var timeout = new CancellationTokenSource(deadline);
            var original = buffer.CurrentSnapshot;
            var originalText = original.GetText();
            var declined = ImmutableArray.CreateBuilder<ISuggestedAction>();
            if (string.Equals(originalText, expected, StringComparison.Ordinal))
                throw new InvalidOperationException($"{scenario}: the Quick Action has no expected edit.");

            try
            {
                while (time.Elapsed < deadline)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(timeout.Token);
                    AssertUnchanged();
                    var product = broker.GetSuggestedActionsSources(view, buffer).OfType<IAsyncSuggestedActionsSource>()
                        .SingleOrDefault(candidate => ReferenceEquals(candidate.GetType().Assembly, release));
                    if (product is not null)
                    {
                        var range = new SnapshotSpan(original, offset, 0);
                        var collector = new ActionCollector();
                        await product.GetSuggestedActionsAsync(codeFixCategory, range,
                            ImmutableArray.Create<ISuggestedActionSetCollector>(collector), timeout.Token);
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(timeout.Token);
                        AssertUnchanged();
                        var action = collector.Sets.SelectMany(set => set.Actions)
                            .SingleOrDefault(item => item.DisplayText == actionLabel);
                        if (action is not null && !declined.Any(previous => ReferenceEquals(previous, action)))
                        {
                            if (!ReferenceEquals(action.GetType().Assembly, release))
                                throw new InvalidOperationException($"{scenario}: the suggested action did not come from the verified extension.");
                            action.Invoke(timeout.Token);
                            AssertDiskIntact();
                            var current = buffer.CurrentSnapshot;
                            if (!IsOriginalSnapshot(current))
                            {
                                if (current.Version.VersionNumber == original.Version.VersionNumber ||
                                    !string.Equals(current.GetText(), expected, StringComparison.Ordinal))
                                {
                                    Write(run, $"{scenario}.QuickAction.Outcome=UnexpectedEdit; NoOpRetries={declined.Count}; InitialVersion={original.Version.VersionNumber}; CurrentVersion={current.Version.VersionNumber}");
                                    throw new InvalidOperationException($"{scenario}: the Quick Action produced an unexpected buffer edit.");
                                }

                                Write(run, $"{scenario}.QuickAction.Outcome=Applied; NoOpRetries={declined.Count}; DiskIntact=True");
                                return;
                            }

                            // The product can decline an action when its workspace changed while rechecking it.
                            // Query again only while the original snapshot and the authored file both remain intact.
                            declined.Add(action);
                            Write(run, $"{scenario}.QuickAction.Outcome=NoEdit; NoOpRetries={declined.Count}; SnapshotVersion={original.Version.VersionNumber}; DiskIntact=True");
                        }
                    }

                    await Task.Delay(250, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
            }

            Write(run, $"{scenario}.QuickAction.Outcome=TimedOut; NoOpRetries={declined.Count}");
            throw new TimeoutException($"{scenario}: no verified edit for '{actionLabel}' within the deadline ({declined.Count} no-op invocations).");

            bool IsOriginalSnapshot(ITextSnapshot snapshot) =>
                ReferenceEquals(snapshot, original) && snapshot.Version.VersionNumber == original.Version.VersionNumber &&
                string.Equals(snapshot.GetText(), originalText, StringComparison.Ordinal);

            void AssertUnchanged()
            {
                if (view.IsClosed) throw new InvalidOperationException("The disposable fixture editor closed.");
                AssertDiskIntact();
                var current = buffer.CurrentSnapshot;
                if (IsOriginalSnapshot(current)) return;
                Write(run, $"{scenario}.QuickAction.Outcome=SnapshotChangedWhileWaiting; NoOpRetries={declined.Count}; InitialVersion={original.Version.VersionNumber}; CurrentVersion={current.Version.VersionNumber}");
                throw new InvalidOperationException($"{scenario}: the editor buffer changed while waiting for a fresh Quick Action.");
            }

            void AssertDiskIntact()
            {
                if (File.Exists(fixture) && HashFile(fixture) == initialHash) return;
                Write(run, $"{scenario}.QuickAction.Outcome=DiskChanged; NoOpRetries={declined.Count}");
                throw new InvalidOperationException($"{scenario}: the on-disk fixture changed during the Quick Action.");
            }
        }
    }

    private sealed class ActionCollector : ISuggestedActionSetCollector
    {
        internal ConcurrentQueue<SuggestedActionSet> Sets { get; } = new();
        public string Priority => DefaultOrderings.Default;
        public void Add(SuggestedActionSet item) => Sets.Enqueue(item);
        public void Complete() { }
    }

    private static async Task WaitUntilAsync(IWpfTextView view, string phase, Func<bool> predicate, int pollMilliseconds = 250, int timeoutSeconds = DefaultWaitSeconds)
    {
        var time = Stopwatch.StartNew();
        do
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (view.IsClosed) throw new InvalidOperationException("The disposable fixture editor closed.");
            if (predicate()) return;
            await Task.Delay(pollMilliseconds);
        } while (time.Elapsed < TimeSpan.FromSeconds(timeoutSeconds));

        throw new TimeoutException($"Timed out waiting for {phase}.");
    }

    private static string? PendingDiagnostic(ErrorListObserver table, string fixture, ITagAggregator<IErrorTag> tags,
        ITextSnapshot snapshot)
    {
        foreach (var code in DiagnosticCodes)
        {
            var row = table.Find(fixture, code).FirstOrDefault();
            if (row is not null)
                return $"Error List {code} at {row.Line + 1},{row.Column + 1}: {row.Message}";
        }
        foreach (var tag in GetDiagnosticTags(tags, snapshot))
        {
            if (IsResourceTypeTag(tag.Tooltip) || IsCommandParameterTag(tag.Tooltip) ||
                tag.Tooltip.IndexOf(DiagnosticCode, StringComparison.Ordinal) >= 0 ||
                tag.Tooltip.IndexOf(OrdinaryDiagnosticCode, StringComparison.Ordinal) >= 0 ||
                tag.Tooltip.IndexOf("Compiled binding:", StringComparison.Ordinal) >= 0 ||
                tag.Tooltip.IndexOf("Binding path '", StringComparison.Ordinal) >= 0)
                return $"Underline at {tag.Span.Start.Position}: {tag.Tooltip}";
        }
        return null;
    }

    private static bool IsCommandParameterTag(string tooltip) =>
        tooltip.IndexOf(CommandParameterCode, StringComparison.Ordinal) >= 0 ||
        tooltip.StartsWith("CommandParameter of type ", StringComparison.Ordinal);

    private static bool IsResourceTypeTag(string tooltip) =>
        tooltip.IndexOf(ResourceTypeDiagnosticCode, StringComparison.Ordinal) >= 0 ||
        tooltip.StartsWith("Resource '", StringComparison.Ordinal) && tooltip.IndexOf(ResourceTypeMessage, StringComparison.Ordinal) >= 0;

    private static (SnapshotSpan Span, string Type, string Tooltip)[] GetDiagnosticTags(
        ITagAggregator<IErrorTag> tags, ITextSnapshot snapshot, bool includeAllTypes = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return tags.GetTags(new SnapshotSpan(snapshot, 0, snapshot.Length))
            .Where(tag => includeAllTypes ||
                string.Equals(tag.Tag.ErrorType, PredefinedErrorTypeNames.OtherError, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag.Tag.ErrorType, PredefinedErrorTypeNames.Warning, StringComparison.OrdinalIgnoreCase))
            .SelectMany(tag => tag.Span.GetSpans(snapshot).Select(span =>
                (span, tag.Tag.ErrorType, TooltipText(tag.Tag.ToolTipContent))))
            .ToArray();
    }

    private static bool MatchesDiagnostic(string tooltip, string code, string message) =>
        tooltip == message || tooltip == code + ": " + message;

    private static string TooltipText(object? content) => content switch
    {
        string text => text,
        ClassifiedTextElement element => string.Concat(element.Runs.Select(run => run.Text)),
        ContainerElement element => string.Join(" ", element.Elements.Select(TooltipText)),
        _ => content?.ToString() ?? ""
    };

    private static Assembly CheckLoadedRelease(string run, ITableDataSource source)
    {
        var version = Environment.GetEnvironmentVariable("TYPED_XAML_RELEASE_VSIX_VERSION");
        var expectedHash = Environment.GetEnvironmentVariable("TYPED_XAML_RELEASE_ASSEMBLY_SHA");
        var expectedPath = ReadPath("TYPED_XAML_RELEASE_ASSEMBLY_PATH");
        var actual = source.GetType().Assembly;
        if (!Version.TryParse(version, out _) || expectedPath is null || string.IsNullOrEmpty(expectedHash) ||
            actual.GetName().Name != "TypedXaml.Wpf.VisualStudio" || !PathsEqual(actual.Location, expectedPath))
            throw new InvalidOperationException("The diagnostic source assembly did not match the private VSIX deployment.");
        var actualHash = HashFile(actual.Location);
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Loaded product DLL SHA-256 did not match the archive payload: {actualHash}");

        Write(run, $"ReleaseStamp ManifestVersion={version}; RuntimeAssembly={actual.FullName}; Path={actual.Location}; SHA256={actualHash}; SameDeploymentPath=True; SameArchivePayload=True");
        return actual;
    }

    private static void Replace(ITextBuffer buffer, int start, string expected, string value)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (buffer.CurrentSnapshot.GetText(start, expected.Length) != expected || !buffer.Replace(new Span(start, expected.Length), value)
            .GetText(start, value.Length).Equals(value, StringComparison.Ordinal))
            throw new InvalidOperationException($"The fixture buffer refused replacing {expected} with {value}.");
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static string? ReadPath(string key)
    {
        var path = Environment.GetEnvironmentVariable(key);
        if (path is null || path.Length < 3 || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
            return null;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    internal static bool PathsEqual(string? actual, string expected) =>
        actual is not null && actual.Length != 0 && Path.IsPathRooted(actual) &&
        string.Equals(Path.GetFullPath(actual), expected, StringComparison.OrdinalIgnoreCase);

    private static void Capture(string run, string stage, IWpfTextView view)
        => Capture(run, stage, view.VisualElement, view.TextBuffer.ContentType.TypeName + " editor");

    private static void Capture(string run, string stage, System.Windows.FrameworkElement visual, string surface)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            var width = Math.Min(1600, (int)Math.Ceiling(visual.ActualWidth));
            var height = Math.Min(960, (int)Math.Ceiling(visual.ActualHeight));
            if (width < 100 || height < 50) return;
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(run, stage + ".png"));
            encoder.Save(output);
            Write(run, $"Capture={stage}.png; Surface=disposable {surface}");
        }
        catch (Exception exception)
        {
            Write(run, $"CaptureFailed={stage}; {exception.Message}");
        }
    }

    private static void Write(string run, string message)
    {
        using var log = new StreamWriter(new FileStream(Path.Combine(run, "diagnostics.log"), FileMode.Append,
            FileAccess.Write, FileShare.ReadWrite));
        log.WriteLine($"{DateTime.UtcNow:O} {message}");
    }
}
