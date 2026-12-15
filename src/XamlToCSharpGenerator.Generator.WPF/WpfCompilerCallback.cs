using System;
using System.Threading;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.WPF.Diagnostics;

namespace XamlToCSharpGenerator.Generator.WPF;

internal static class WpfCompilerCallback
{
    internal static bool IsRecoverable(Exception error) =>
        error is not (OperationCanceledException or OutOfMemoryException or StackOverflowException or AccessViolationException);

    internal static Diagnostic CreateFailure(string operation, Exception error, CancellationToken cancellationToken,
        string? path = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var location = path is null ? Location.None : Location.Create(path, default, default);
        return Diagnostic.Create(WpfDiagnosticCatalog.CompilerCallbackFailed, location,
            $"Typed XAML failed while {operation}. {error.GetType().Name}: {error.Message}");
    }

    internal static void Run(string operation, CancellationToken cancellationToken, Action<Diagnostic> report,
        Action callback, string? path = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            callback();
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            report(CreateFailure(operation, error, cancellationToken, path));
        }
    }
}
