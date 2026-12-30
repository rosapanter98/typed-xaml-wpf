using System;
using System.ComponentModel.Composition;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Utilities;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(IAsyncQuickInfoSourceProvider))]
[Name("Typed XAML control explanation")]
[ContentType("JSON")]
internal sealed class XamlControlQuickInfoProvider : IAsyncQuickInfoSourceProvider
{
    [Import] internal ITextDocumentFactoryService Documents = null!;
    [Import(typeof(SVsServiceProvider))] internal IServiceProvider Services = null!;

    public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer) => new Source(this, textBuffer);

    // The emitter puts these fields first. Keep caret movement and unrelated JSON
    // files independent of full capture validation or solution queries.
    internal static bool LooksLikeCapture(string prefix)
    {
        if (!prefix.TrimStart().StartsWith("{", StringComparison.Ordinal) ||
            prefix.IndexOf("\"schemaVersion\"", StringComparison.Ordinal) < 0) return false;
        var kind = prefix.IndexOf("\"kind\"", StringComparison.Ordinal);
        if (kind < 0) return false;
        var tail = prefix.Substring(kind + 6).TrimStart();
        return tail.StartsWith(":", StringComparison.Ordinal) &&
            tail.Substring(1).TrimStart().StartsWith("\"control\"", StringComparison.Ordinal);
    }

    // Match the specific row under the caret, including in minified JSON. The
    // strict shared reader verifies the complete document before returning a row.
    internal static (XamlProfileNavigation.Site? Site, TextSpan Span, string Detail)? Read(
        string text, int caret, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (XamlProfileNavigation.Encode(text, caret, ControlExplanationCapture.MaxBytes, out var at) is not { } bytes ||
            text[0] == '\ufeff') return null;
        using var capture = ControlExplanationCapture.Read(bytes, token);
        if (capture is null) return null;
        var root = capture.RootElement;
        var reader = new Utf8JsonReader(bytes);
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            var key = reader.GetString()!;
            reader.Read();
            if (key is not ("bindings" or "causes")) continue;
            var index = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                token.ThrowIfCancellationRequested();
                var start = (int)reader.TokenStartIndex;
                reader.Skip();
                var end = (int)reader.BytesConsumed;
                if (at < start) return null;
                if (at >= end) { index++; continue; }
                var span = new TextSpan(Encoding.UTF8.GetCharCount(bytes, 0, start),
                    Encoding.UTF8.GetCharCount(bytes, start, end - start));
                var row = root.GetProperty(key)[index];
                string Field(string name) => row.GetProperty(name).GetString()!;
                var title = root.GetProperty("control").GetString() + "." + root.GetProperty("property").GetString();
                if (key == "causes") return (null, span, title + Environment.NewLine + Field("detail"));
                var site = new XamlProfileNavigation.Site(Field("file"), row.GetProperty("line").GetInt32(),
                    row.GetProperty("column").GetInt32(), Field("documentHash"), Field("siteId"), control: true);
                var detail = title + Environment.NewLine + Field("member") + " → " + Field("target") +
                    " (" + Field("engine") + ", " + Field("state") + ")";
                if (row.GetProperty("branch").GetString() is { } branch) detail += " · branch " + branch;
                return (site, span, detail + Environment.NewLine + $"F12 opens {site.File}({site.Line},{site.Column}) when the source matches.");
            }
        }
        return null;
    }

    private sealed class Source(XamlControlQuickInfoProvider owner, ITextBuffer buffer) : IAsyncQuickInfoSource
    {
        public void Dispose() { }

        public async Task<QuickInfoItem?> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken cancellationToken)
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                var snapshot = buffer.CurrentSnapshot;
                if (snapshot.Length > ControlExplanationCapture.MaxBytes ||
                    !LooksLikeCapture(snapshot.GetText(0, Math.Min(512, snapshot.Length))) ||
                    session.GetTriggerPoint(snapshot) is not { } point ||
                    !owner.Documents.TryGetTextDocument(buffer, out var file) ||
                    !XamlProfileNavigation.LocalFile(file.FilePath, ".json") ||
                    !XamlProfileCommand.IsSupportedHost(owner.Services)) return null;
                var result = await Task.Run(() => Read(snapshot.GetText(), point.Position, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                return result is { } match && buffer.CurrentSnapshot == snapshot
                    ? new QuickInfoItem(snapshot.CreateTrackingSpan(match.Span.Start, match.Span.Length,
                        SpanTrackingMode.EdgeExclusive), match.Detail)
                    : null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
            catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error)) { return null; }
        }
    }
}
