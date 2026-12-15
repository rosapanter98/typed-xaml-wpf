using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyConditionalCompletionAsync(Project project, string owner, string path, CancellationToken token)
    {
        var source = EditorXaml.Replace("xmlns:x=", "xmlns:tx=\"urn:typed-xaml\" xmlns:x=")
            .Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"", "tx:Scope.DataType=\"local:ViewModel\"");
        var display = new[] { "DisplayText", "DisplayTitle" };
        var length = new[] { "Length" };
        var none = Array.Empty<string>();
        foreach (var (expression, expected) in new[]
        {
            ("{tx:Expression 'Owner?.Owner?.Dis| ?? Name'}", display),
            ("{tx:Expression '(Owner)?.Dis| ?? Name'}", display),
            ("{tx:Expression 'Owner?.Name?.Len| ?? 0'}", length),
            ("{tx:Expression 'Owner?.Name is { Len|: > 0 } ? Name : null'}", length),
            ("{tx:Expression 'Owner?.Name.Len| ?? 0'}", length),
            ("{tx:Expression 'CanEdit?.Dis|'}", none),
            ("{tx:Expression 'Owner?.Missing?.Dis|'}", none),
            ("{tx:Expression 'Owner?.ToString()?.Dis|'}", none),
            ("{tx:Bind Owner?.Dis|}", none),
            ("{Binding Owner?.Dis|}", none)
        })
        {
            var marked = source.Replace("{Binding Name}", expression);
            var caret = marked.IndexOf('|');
            var markup = marked.Remove(caret, 1);
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { project },
                new[] { owner }, path, markup, caret, token).ConfigureAwait(false);
            Require(expected.Length == 0 ? list is null :
                list is not null && list.Members.SequenceEqual(expected) && list.Span.End == caret && list.Span.Length == 3,
                "Unexpected conditional completion in " + expression + " (" +
                (list is null ? "none" : string.Join(", ", list.Members)) + ").");
        }
    }
}
