using System;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Commanding;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.Commanding.Commands;
using Microsoft.VisualStudio.Utilities;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(ICommandHandler))]
[Name("Typed XAML profile navigation")]
[ContentType("JSON")]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class XamlProfileCommand : ICommandHandler<GoToDefinitionCommandArgs>
{
    private readonly ITextDocumentFactoryService documents;
    private readonly VisualStudioWorkspace workspace;
    private readonly IServiceProvider services;
    private readonly IVsEditorAdaptersFactoryService adapters;
    private readonly ConditionalWeakTable<ITextSnapshot, Header> headers = new();
    private bool? supportedHost;

    // Command state runs on caret moves. Inspect a bounded header once per snapshot,
    // leaving full parsing and all solution access to the F12 command.
    private sealed class Header(ITextSnapshot snapshot)
    {
        internal bool Candidate { get; } = snapshot.Length <= XamlProfileNavigation.MaxBytes &&
            XamlProfileNavigation.LooksLikeCapture(snapshot.GetText(0, Math.Min(snapshot.Length, 512)));
    }

    [ImportingConstructor]
    public XamlProfileCommand(ITextDocumentFactoryService documents, VisualStudioWorkspace workspace,
        [Import(typeof(SVsServiceProvider))] IServiceProvider services, IVsEditorAdaptersFactoryService adapters)
    {
        this.documents = documents;
        this.workspace = workspace;
        this.services = services;
        this.adapters = adapters;
    }

    public string DisplayName => "Go to profiled XAML";
    public CommandState GetCommandState(GoToDefinitionCommandArgs args)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try { return Candidate(args) ? CommandState.Available : CommandState.Unspecified; }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error)) { return CommandState.Unspecified; }
    }

    internal static bool SupportsHost(object? release) =>
        release is string version && version.StartsWith("18.", StringComparison.Ordinal);

    private bool Candidate(GoToDefinitionCommandArgs args)
    {
        if (args.SubjectBuffer != args.TextView.TextBuffer ||
            !headers.GetValue(args.SubjectBuffer.CurrentSnapshot, static snapshot => new Header(snapshot)).Candidate ||
            !documents.TryGetTextDocument(args.SubjectBuffer, out var document) ||
            !XamlProfileNavigation.LocalFile(document.FilePath, ".json")) return false;
        ThreadHelper.ThrowIfNotOnUIThread();
        return supportedHost ??= IsSupportedHost(services);
    }

    internal static bool IsSupportedHost(IServiceProvider services)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return services.GetService(typeof(SVsShell)) is IVsShell shell &&
            shell.GetProperty((int)__VSSPROPID5.VSSPROPID_ReleaseVersion, out var release) >= 0 &&
            SupportsHost(release);
    }

    public bool ExecuteCommand(GoToDefinitionCommandArgs args, CommandExecutionContext context)
    {
        var token = context.OperationContext.UserCancellationToken;
        try
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!Candidate(args)) return false;
            var point = args.TextView.Caret.Position.BufferPosition;
            return ThreadHelper.JoinableTaskFactory.Run(() => NavigateAsync(point, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return true; }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            Trace.TraceWarning("Typed XAML profile navigation failed: {0}", error.Message);
            return false;
        }
    }

    private async Task<bool> NavigateAsync(SnapshotPoint point, CancellationToken token)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        var solution = workspace.CurrentSolution;
        var snapshot = point.Snapshot;
        bool Current() => snapshot.TextBuffer.CurrentSnapshot == snapshot && ReferenceEquals(workspace.CurrentSolution, solution);
        var (site, error) = await Task.Run(() => XamlProfileNavigation.Read(snapshot.GetText(), point.Position, token),
            token).ConfigureAwait(false);
        if (site is null)
        {
            if (error is null) return false;
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (Current()) Status(error);
            return true;
        }
        var pages = await Task.Run(() => XamlProfileNavigation.Pages(solution, site, token).ToArray(), token)
            .ConfigureAwait(false);
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        if (!Current()) return true;
        var open = XamlNavigationAction.OpenPages(services, adapters, pages, token);
        var (target, issue) = await Task.Run(() => XamlProfileNavigation.Resolve(site, pages, open.ToDictionary(
            entry => entry.Key, entry => entry.Value is { } text ? SourceText.From(text.GetText()) : null,
            StringComparer.OrdinalIgnoreCase), token), token).ConfigureAwait(false);
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        if (!Current()) return true;
        if (target is null)
            Status(issue!);
        else if (open.Values.Any(text => text is null || text.TextBuffer.CurrentSnapshot != text) ||
            services.GetService(typeof(SVsSolution)) is not IVsSolution vs ||
            XamlProjectOwnership.FindOwners(vs, target.Path) is not { Count: > 0 } ||
            !XamlNavigationAction.ShowTarget(services, adapters, target))
            Status(XamlProfileNavigation.Stale);
        return true;
    }

    private void Status(string message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (services.GetService(typeof(SVsStatusbar)) is IVsStatusbar bar) bar.SetText(message);
    }
}
