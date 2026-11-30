using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.WPF.Binding;

// One Native page only. Original compilations and declaration trees remain intact;
// private validation snapshots are never used for XAML scope/type resolution.
internal sealed class WpfBindingValidationSession
{
    private readonly Dictionary<Query, Request> requests = new();
    private Compilation? inputCompilation;
    private Compilation? baseCompilation;
    private int nextMethod;

    internal bool Unsupported { get; private set; }
    internal bool HasPending => requests.Values.Any(request => request.Snapshot is null);

    internal Compilation PrepareCompilation(Compilation input, Func<Compilation> prepare)
    {
        if (inputCompilation is null)
        {
            inputCompilation = input;
            baseCompilation = prepare();
        }
        else if (!ReferenceEquals(inputCompilation, input))
        {
            Unsupported = true;
            return prepare();
        }
        return baseCompilation!;
    }

    internal WpfBindingValidationContext.Snapshot GetSnapshot(BindingContext context,
        string methodName, string parameters, string expression, string returnType)
    {
        var owner = context.NativeTemplateFactoryOwner ?? context.Document.ClassName;
        var fullOwner = string.IsNullOrEmpty(context.Document.ClassNamespace)
            ? owner : context.Document.ClassNamespace + "." + owner;
        var ownerType = context.Compilation.GetTypeByMetadataName(fullOwner);
        // Renaming a probe must not hide an existing reserved-name collision.
        if (!ReferenceEquals(baseCompilation, context.Compilation) ||
            ownerType?.GetMembers(methodName).Length > 0)
        {
            Unsupported = true;
            throw new WpfPendingBindingValidationException(this);
        }
        var key = new Query(fullOwner, methodName, parameters, expression, returnType);
        if (!requests.TryGetValue(key, out var request))
        {
            string unique;
            do { unique = methodName + "_Batch" + nextMethod++; }
            while (ownerType?.GetMembers(unique).Length > 0);
            request = new Request(WpfBindingValidationContext.Create(context, unique, parameters, expression, returnType));
            requests.Add(key, request);
        }
        return request.Snapshot ?? throw new WpfPendingBindingValidationException(this);
    }

    internal void RequireSerial()
    {
        Unsupported = true;
        throw new WpfPendingBindingValidationException(this);
    }

    internal bool CompletePending(CancellationToken cancellationToken)
    {
        var pending = requests.Values.Where(request => request.Snapshot is null).ToArray();
        var compilation = baseCompilation!.AddSyntaxTrees(pending.Select(request => request.Tree));
        foreach (var request in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = compilation.GetSemanticModel(request.Tree);
            var diagnostics = model.GetDiagnostics(cancellationToken: cancellationToken);
            // Error ownership can span partial declarations. Preserve the original
            // serial diagnostics rather than attempting to remap a failed batch.
            if (diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) return false;
            request.Snapshot = new(compilation, request.Tree, model, diagnostics);
        }
        return true;
    }

    private sealed record Query(string Owner, string Method, string Parameters, string Expression, string ReturnType);
    private sealed class Request(SyntaxTree tree)
    {
        internal SyntaxTree Tree { get; } = tree;
        internal WpfBindingValidationContext.Snapshot? Snapshot { get; set; }
    }
}

internal sealed class WpfPendingBindingValidationException(WpfBindingValidationSession session) : Exception
{
    internal WpfBindingValidationSession Session { get; } = session;
}
