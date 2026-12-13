using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Typed members or element names valid at the editor caret in a Native view.</summary>
public sealed record WpfBindingMemberCompletion(TextSpan Span, ImmutableArray<string> Members)
{
    /// <summary>A missing canonical prefix to declare only if the user accepts a matching member.</summary>
    public WpfBindingMigrationQuickFix? Import { get; private init; }

    /// <summary>Combines a member and its required namespace in one snapshot-checked undo operation.</summary>
    public WpfBindingMigrationQuickFix? WithImport(string member) =>
        Import is { } fix && Members.Contains(member)
            ? new WpfBindingMigrationQuickFix(fix.AttributeSpan,
                fix.Edits.Add(new WpfBindingMigrationEdit(Span.Start, fix.SourceSnapshot.Substring(Span.Start, Span.Length), member)),
                fix.SourceSnapshot) { ImportsTypedNamespace = true }
            : null;

    /// <summary>Resolves typed paths, calls, grid columns and label targets without executing application code.</summary>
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
        var import = WpfBindingMigrationService.FindNamespaceImport(input, compilation, span, options);
        var probe = CloseIncompleteCall(input.Text, span, marker);
        var text = input.Text.Remove(start, span.Length).Insert(start, probe);
        if (import is not null)
            text = text.Insert(import.Edits[0].Start, import.Edits[0].NewText);
        // Native parsing owns prefix resolution (including project prefixes), typed scopes
        // and quoted expressions. Only a supported typed operand can consume the probe.
        var members = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        var query = new WpfNativePathQuery { ProbeMember = marker, Prefix = prefix, Members = members };
        WpfNativeBindingCompiler.CollectPathMembers(input with { Text = text }, compilation, options, namespaceOnly,
            query, cancellationToken);
        return members.Count == 0 ? null : new WpfBindingMemberCompletion(span, members.ToImmutableArray()) { Import = import };
    }

    // List Members also runs immediately after '(' or ',' before the user has
    // finished the expression. Complete delimiters only in the probe copy.
    private static string CloseIncompleteCall(string source, TextSpan span, string marker)
    {
        var end = span.End;
        while (end < source.Length && char.IsWhiteSpace(source[end])) end++;
        if (end == source.Length || source[end] is not ('}' or '"' or '\'')) return marker;
        var open = source.LastIndexOf('{', Math.Max(0, span.Start - 1));
        if (open < 0 || open >= span.Start) return marker;
        var head = source.Substring(open + 1, span.Start - open - 1);
        var space = head.IndexOfAny([' ', '\t', '\r', '\n']);
        if (space <= 0 || !head.Substring(0, space).EndsWith(":Call", StringComparison.Ordinal)) return marker;
        var expression = head.Substring(space) + marker;
        if (SyntaxFactory.ParseExpression(expression) is InvocationExpressionSyntax { ArgumentList.CloseParenToken.IsMissing: true })
            marker += ")";
        return source[end] == '}' ? marker : marker + "}";
    }
}
