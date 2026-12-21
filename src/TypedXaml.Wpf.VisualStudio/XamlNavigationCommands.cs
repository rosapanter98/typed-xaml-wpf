using System;
using System.ComponentModel.Composition;
using System.Diagnostics;
using Microsoft.VisualStudio.Commanding;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.Commanding;
using Microsoft.VisualStudio.Text.Editor.Commanding.Commands;
using Microsoft.VisualStudio.Utilities;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(ICommandHandler))]
[Name("Typed XAML navigation")]
[ContentType("XAML")]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class XamlNavigationCommands : ICommandHandler<GoToDefinitionCommandArgs>,
    ICommandHandler<FindReferencesCommandArgs>
{
    private readonly ITextDocumentFactoryService documents;
    private readonly VisualStudioWorkspace workspace;
    private readonly IServiceProvider services;
    private readonly IVsEditorAdaptersFactoryService adapters;

    [ImportingConstructor]
    public XamlNavigationCommands(ITextDocumentFactoryService documents, VisualStudioWorkspace workspace,
        [Import(typeof(SVsServiceProvider))] IServiceProvider services, IVsEditorAdaptersFactoryService adapters)
    {
        this.documents = documents;
        this.workspace = workspace;
        this.services = services;
        this.adapters = adapters;
    }

    public string DisplayName => "Typed XAML navigation";
    public CommandState GetCommandState(GoToDefinitionCommandArgs args) => State(args);
    public CommandState GetCommandState(FindReferencesCommandArgs args) => State(args);
    public bool ExecuteCommand(GoToDefinitionCommandArgs args, CommandExecutionContext context) =>
        Execute(args, context, references: false);
    public bool ExecuteCommand(FindReferencesCommandArgs args, CommandExecutionContext context) =>
        Execute(args, context, references: true);

    // The command broker may ask on every caret move. Only resolve symbols on invocation.
    private static CommandState State(EditorCommandArgs args) =>
        args.SubjectBuffer == args.TextView.TextBuffer &&
        XamlNavigationAction.MayContainBinding(new SnapshotSpan(args.TextView.Caret.Position.BufferPosition, 0))
            ? CommandState.Available : CommandState.Unspecified;

    private bool Execute(EditorCommandArgs args, CommandExecutionContext context, bool references)
    {
        if (args.SubjectBuffer != args.TextView.TextBuffer ||
            !documents.TryGetTextDocument(args.SubjectBuffer, out var document)) return false;
        var selection = new SnapshotSpan(args.TextView.Caret.Position.BufferPosition, 0);
        var token = context.OperationContext.UserCancellationToken;
        try
        {
            return ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                using var action = await XamlNavigationAction.CreateAsync(workspace, services, adapters,
                    System.IO.Path.GetFullPath(document.FilePath), selection, token);
                if (action is null) return false;
                if (references) return await action.ShowReferencesAsync(token);
                await action.NavigateAsync(token);
                return true;
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return true; }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            Trace.TraceWarning("Typed XAML navigation failed: {0}", error.Message);
            return false;
        }
    }
}
