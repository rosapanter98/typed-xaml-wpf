using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    internal static bool TryImagePhasePath(string source, BindingContext context, out string path)
    {
        path = "";
        if (!new MarkupExpressionParser().TryParseMarkupExtension(source.Trim(), out var markup) ||
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Binding ||
            markup.Arguments.Length != 1 || markup.Arguments[0] is { IsNamed: true, Name: not "Path" })
            return false;

        var argument = markup.Arguments[0];
        path = XamlQuotedValueSemantics.TrimAndUnquote(argument.RawValue ?? argument.Value).Trim();
        return SyntaxFacts.IsValidIdentifier(path);
    }

    private void RewriteImagePhase(XamlObjectNode node, XamlPropertyAssignment assignment, INamedTypeSymbol? host,
        BindingContext context)
    {
        if (!context.Document.IsClassBacked || assignment.Condition is not null || assignment.Value.Trim() != "1" ||
            host is null || !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "Image", context.Compilation, out var image) ||
            !SymbolEqualityComparer.Default.Equals(host, image))
        {
            Report(context, assignment.Line, assignment.Column, "Use tx:Image.Phase=\"1\" on a WPF Image in a class-backed view.");
            return;
        }

        var source = node.PropertyAssignments.FirstOrDefault(p => p is { PropertyName: "Source", XmlNamespace.Length: 0 });
        if (source is null || source.Condition is not null || !TryImagePhasePath(source.Value, context, out var path) ||
            !attributes.TryGetValue((assignment.Line, assignment.Column), out var phase) || phase.Length != 1 ||
            !attributes.TryGetValue((source.Line, source.Column), out var original) || original.Length != 1)
        {
            Report(context, assignment.Line, assignment.Column,
                "tx:Image.Phase requires Source=\"{Binding Thumbnail}\" with one direct property and no options.");
            return;
        }

        // Phase still uses a WPF Binding at runtime. Only offer editor help for a known typed scope.
        if (context.NativePathQuery is { } query && context.DataType is { } model)
        {
            IPropertySymbol? Readable(string name) =>
                TypeMemberFinder.FindProperty(model, name) is { CanBeReferencedByName: true } property &&
                WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false) ? property : null;

            if (query.ProbeMember == path && query.Members is { } members)
            {
                foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(model))
                foreach (var candidate in type.GetMembers().OfType<IPropertySymbol>())
                    if (candidate.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                        SyntaxFacts.IsValidIdentifier(candidate.Name) && Readable(candidate.Name) is not null)
                        members.Add(candidate.Name);
            }
            else if (query.RecordImageProperty is { } record && Readable(path) is { } property)
                record(source, property);
        }

        if (IsDesignerPreview)
        {
            phase[0].Remove();
            return;
        }
        behaviorOwner ??= "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
        behaviors |= WpfControlBehavior.ImagePhase;
        original[0].Remove();
        phase[0].Value = path;
        QueuePropertyAttribute(assignment, context, XName.Get(behaviorOwner + ".ImagePhase", "clr-namespace:" + context.Document.ClassNamespace));
    }
}
