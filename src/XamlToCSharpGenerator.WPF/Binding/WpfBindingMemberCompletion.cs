using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Public properties visible on the authored Native binding's receiver at the editor caret.</summary>
public sealed record WpfBindingMemberCompletion(TextSpan Span, ImmutableArray<string> Members)
{
    /// <summary>Finds property names in a simple ambient tx:Bind path without evaluating application code.</summary>
    public static WpfBindingMemberCompletion? Find(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        bool namespaceOnly, int caret, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (compilation.Language != LanguageNames.CSharp || caret < 0 || caret > input.Text.Length ||
            input.SourceItemGroup is not ("Page" or "ApplicationDefinition"))
            return null;

        var start = caret;
        var end = caret;
        while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(input.Text[start - 1])) start--;
        if (start > 0 && input.Text[start - 1] == '@') start--;
        while (end < input.Text.Length && SyntaxFacts.IsIdentifierPartCharacter(input.Text[end])) end++;
        var span = TextSpan.FromBounds(start, end);
        var prefix = input.Text.Substring(start, caret - start).TrimStart('@');
        // Resolve the receiver through the same Roslyn lookup as a typed binding, even when the
        // authored word is empty or already names a property. The editor buffer is never modified.
        var marker = "__TypedXamlCompletion_" + Guid.NewGuid().ToString("N");
        var text = input.Text.Remove(start, span.Length).Insert(start, marker);
        if (WpfBindingMigrationEdits.TryRead(text) is not { } authored ||
            !authored.HasSelectedBind(new TextSpan(start, marker.Length))) return null;

        var members = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        var query = new WpfNativePathQuery { ProbeMember = marker, Prefix = prefix, Members = members };
        WpfNativeBindingCompiler.CollectPathMembers(input with { Text = text }, compilation, options, namespaceOnly,
            query, cancellationToken);
        return members.Count == 0 ? null : new WpfBindingMemberCompletion(span, members.ToImmutableArray());
    }
}
