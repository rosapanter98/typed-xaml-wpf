using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Utilities;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(IAsyncQuickInfoSourceProvider))]
[Name("Typed XAML property Quick Info")]
[ContentType("XAML")]
internal sealed class XamlPropertyQuickInfoProvider : IAsyncQuickInfoSourceProvider
{
    [Import] internal ITextDocumentFactoryService Documents = null!;
    [Import] internal VisualStudioWorkspace Workspace = null!;
    [Import(typeof(SVsServiceProvider))] internal IServiceProvider Services = null!;

    public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer) => new Source(this, textBuffer);

    private static readonly SymbolDisplayFormat Signature = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeType,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat HandlerSignature = Signature
        .WithMemberOptions(Signature.MemberOptions | SymbolDisplayMemberOptions.IncludeParameters)
        .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName);

    internal static async Task<(TextSpan Span, string Content)?> FindAsync(Project[] contexts,
        IReadOnlyCollection<string> owners, string path, string text, int position, CancellationToken token)
    {
        var projects = contexts.Where(p => p.Language == LanguageNames.CSharp).ToArray();
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return null;
        (TextSpan Span, string Content)? common = null;
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            var scope = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, text, token).ConfigureAwait(false);
            if (scope is not { } page) return null;
            var detail = position < 0 ? null : XamlTemplatePartEditor.Find(project, page.Input, page.Compilation,
                page.Options, new TextSpan(position, 0), token)?.Hover(position);
            if (!page.Dictionary)
                detail ??= XamlFormProperties.Hover(project, page.Input, page.Compilation, page.Options, position, token);
            if (position >= 0 && XamlBindingQuickFixProvider.SupportsEditor36(project))
                detail ??= WpfTypedXamlSyntaxCompletion.TryHover(page.Input, page.Compilation,
                    page.Options, position, token, XamlBindingQuickFixProvider.SupportsEditor38(project),
                    XamlBindingQuickFixProvider.SupportsEditor39(project));
            if (detail is { } info)
            {
                if (common is { } prior && prior != info) return null;
                common = info;
                continue;
            }
            var bindingPage = XamlBindingNavigation.GetPage(page.Input, page.Compilation, page.Options, project, token);
            var hits = bindingPage.References.Where(hit => hit.Span.Contains(position)).Take(2).ToArray();
            var decisions = bindingPage.Explanations.Where(item => item.Span.Contains(position)).Take(2).ToArray();
            var decision = decisions.Length == 1 ? decisions[0] : null;
            var locHits = hits.Length == 0 && decision is null
                ? bindingPage.Localizations.Where(loc => loc.ValueSpan.Contains(position)).Take(2).ToArray()
                : Array.Empty<WpfLocalizationReference>();
            (TextSpan Span, string Content) current;
            if (hits.Length == 1)
            {
                var property = hits[0].Property;
                var content = property.ToDisplayString(Signature);
                var summary = Summary(property.GetDocumentationCommentXml(cancellationToken: token));
                if (summary.Length > 0) content += Environment.NewLine + summary;
                if (decision is not null)
                    content += Environment.NewLine + FormatDecision(decision, bindingPage.Report);
                if (bindingPage.Report && WpfRefreshDetails.ForProperty(property) is { } refresh &&
                    decision?.Message.Contains(refresh) != true)
                    content += Environment.NewLine + refresh;
                current = (hits[0].Span, content);
            }
            else if (hits.Length == 0 && decision is not null)
                current = (decision.Span, FormatDecision(decision, bindingPage.Report));
            else if (hits.Length == 0 && bindingPage.GenericTypes.FirstOrDefault(g => g.Argument.Contains(position) ||
                g.Directive.Contains(position)) is { Control: { } control } generic)
            {
                var content = control.ToDisplayString() + Environment.NewLine + (generic.Inferred
                    ? $"Auto inferred {generic.Type.ToDisplayString()} from the typed collection."
                    : "tx:TypeArguments supplies the generic arguments at compile time.");
                current = (generic.Directive.Contains(position) ? generic.Directive : generic.Argument, content);
            }
            else if (locHits.Length == 1)
            {
                var loc = locHits[0];
                var span = loc.KeySpan.Contains(position) ? loc.KeySpan : loc.ValueSpan;
                var content = loc.Property.ToDisplayString(Signature);
                if (loc.DefaultValue is not null)
                    content += Environment.NewLine + $"Default: \"{loc.DefaultValue}\"";
                else
                {
                    var summary = Summary(loc.Property.GetDocumentationCommentXml(cancellationToken: token));
                    if (summary.Length > 0) content += Environment.NewLine + summary;
                }
                content += Environment.NewLine +
                    $"Compile-time localization via {loc.SourceType.Name}.ResourceManager (follows FrameworkElement.Language).";
                current = (span, content);
            }
            else if (hits.Length == 0 && bindingPage.Handlers.FirstOrDefault(h => h.ValueSpan.Contains(position)) is { Method: { } method } handler)
            {
                var content = method.ToDisplayString(HandlerSignature);
                var summary = Summary(method.GetDocumentationCommentXml(cancellationToken: token));
                if (summary.Length > 0) content += Environment.NewLine + summary;
                current = (handler.MethodSpan.Contains(position) ? handler.MethodSpan : handler.ValueSpan, content);
            }
            else if (hits.Length == 0 && XamlTemplateEditor.Hover(project, page.Input, page.Compilation,
                page.Options, position, token) is { } template)
                current = template;
            else return null;
            if (common is { } previous && previous != current) return null;
            common = current;
        }
        return common;
    }

    internal static string FormatDecision(WpfBindingExplanation decision, bool detailedReport)
    {
        if (detailedReport) return decision.Message;
        if (string.Equals(decision.Engine, "Direct", StringComparison.Ordinal))
        {
            return decision.ReasonCode switch
            {
                "direct-one-way" => "Direct binding (OneWay)",
                "direct-two-way" => "Direct binding (TwoWay)",
                "direct-one-time" => "Direct binding (OneTime)",
                "direct-expression" => "Direct binding (expression)",
                "direct-element-name" => "Direct binding (element name)",
                "direct-data-trigger" => "Direct binding (DataTrigger)",
                "direct-column" => "Direct binding (DataGrid column)",
                _ => "Direct binding"
            };
        }

        const string marker = " binding. ";
        var index = decision.Message.IndexOf(marker, StringComparison.Ordinal);
        var reason = index >= 0 ? decision.Message.Substring(index + marker.Length).Trim() : decision.Message;
        return reason.Length > 0 ? "WPF binding: " + reason : "WPF binding";
    }

    internal static string Summary(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return "";
        try
        {
            using var input = new StringReader(xml);
            using var reader = XmlReader.Create(input,
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            if (XElement.Load(reader).Element("summary") is not { } summary) return "";
            foreach (var tag in summary.Descendants().Where(e => e.Name.LocalName is "see" or "paramref" or "typeparamref").ToArray())
            {
                var reference = tag.Attribute("cref")?.Value;
                if (reference?.Length > 2 && reference[1] == ':') reference = reference.Substring(2);
                tag.ReplaceWith(tag.Value.Length > 0 ? tag.Value :
                    tag.Attribute("langword")?.Value ?? tag.Attribute("name")?.Value ?? reference ?? "");
            }
            return string.Join(" ", summary.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
        catch (XmlException) { return ""; }
    }

    private sealed class Source(XamlPropertyQuickInfoProvider provider, ITextBuffer buffer) : IAsyncQuickInfoSource
    {
        public void Dispose() { }

        public async Task<QuickInfoItem?> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken cancellationToken)
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                var snapshot = buffer.CurrentSnapshot;
                if (session.GetTriggerPoint(snapshot) is not { } point || point.Position >= snapshot.Length ||
                    !provider.Documents.TryGetTextDocument(buffer, out var document) ||
                    !string.Equals(Path.GetExtension(document.FilePath), ".xaml", StringComparison.OrdinalIgnoreCase))
                    return null;

                // Avoid starting semantic analysis when hovering ordinary WPF elements or text.
                var start = point.Position;
                while (start > 0 && point.Position - start < 65536 && snapshot[start - 1] != '<') start--;
                var probeEnd = point.Position;
                while (probeEnd < snapshot.Length && probeEnd - point.Position < 64 &&
                    !char.IsWhiteSpace(snapshot[probeEnd]) && snapshot[probeEnd] is not ('"' or '\'' or '}' or '>'))
                    probeEnd++;
                if (probeEnd < snapshot.Length && char.IsWhiteSpace(snapshot[probeEnd]))
                    probeEnd++;
                var tagSlice = snapshot.GetText(start, Math.Min(snapshot.Length - start, point.Position - start + 128));
                if (!XamlBindingMemberCompletionProvider.InTypedAttribute(
                        snapshot.GetText(start, probeEnd - start), typedCharacter: false) &&
                    XamlFormProperties.PropertySpan(tagSlice, point.Position - start) is null &&
                    !WpfTypedXamlSyntaxCompletion.MayBeSyntaxHover(tagSlice, point.Position - start)) return null;

                var path = Path.GetFullPath(document.FilePath);
                if (provider.Services.GetService(typeof(SVsSolution)) is not IVsSolution vs ||
                    XamlProjectOwnership.FindOwners(vs, path) is not { Count: > 0 } owners) return null;
                // Undoing a C# rename can publish a new Roslyn solution during hover.
                // Recompute once if only the solution changed. Never return a stale span.
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var solution = provider.Workspace.CurrentSolution;
                    var result = await Task.Run(() => FindAsync(
                        XamlProjectOwnership.Contexts(solution, owners, cancellationToken), owners, path,
                        snapshot.GetText(), point.Position, cancellationToken), cancellationToken).ConfigureAwait(false);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                    if (buffer.CurrentSnapshot != snapshot ||
                        XamlProjectOwnership.FindOwners(vs, path) is not { } now ||
                        !new HashSet<string>(owners, StringComparer.OrdinalIgnoreCase).SetEquals(now)) return null;
                    if (!ReferenceEquals(solution, provider.Workspace.CurrentSolution)) continue;
                    if (result is not { } info) return null;
                    return new QuickInfoItem(snapshot.CreateTrackingSpan(info.Span.Start, info.Span.Length,
                        SpanTrackingMode.EdgeExclusive), info.Content);
                }
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
            catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or
                ArgumentException or InvalidOperationException)
            {
                Trace.TraceWarning("Typed XAML Quick Info could not analyze the active view: {0}", error.Message);
                return null;
            }
        }
    }
}
