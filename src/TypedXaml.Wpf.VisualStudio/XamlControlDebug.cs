using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlControlDebug
{
    internal sealed class Link(string role, XamlBindingNavigation.Target target)
    {
        internal string Role { get; } = role;
        internal XamlBindingNavigation.Target Target { get; } = target;
        internal string Label => $"Go to {Role} '{Target.Name}'";
    }

    internal sealed class Plan(string view, string subject, string expression, ImmutableArray<Link> links)
    {
        internal string Subject { get; } = subject;
        internal string Expression { get; } = expression;
        internal ImmutableArray<Link> Links { get; } = links;
        internal string Label => $"Copy Watch expression for '{Subject}'";
        internal string Preview { get; } = $"Pause on the UI thread in {view} after InitializeComponent()." +
            Environment.NewLine + "Paste into Watch to explain the current state." + Environment.NewLine + expression +
            string.Concat(links.Select(link => Environment.NewLine + link.Role + " → " + link.Target.Name));

        internal bool Agrees(Plan other) => Expression == other.Expression && Preview == other.Preview &&
            Links.Length == other.Links.Length && Links.Zip(other.Links, (a, b) => a.Target.SameDeclaration(b.Target)).All(x => x);
    }

    internal static async Task<Plan?> FindAsync(IReadOnlyCollection<Project> contexts, IReadOnlyCollection<string> owners,
        string path, string text, TextSpan selection, CancellationToken token)
    {
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(contexts, owners)) return null;
        Plan? agreed = null;
        foreach (var project in contexts)
        {
            token.ThrowIfCancellationRequested();
            if (!XamlBindingQuickFixProvider.SupportsEditor310(project) ||
                !WpfBindingProfileEmitter.Enabled(project.ParseOptions as CSharpParseOptions)) return null;
            var scope = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, text, token,
                selectedOnly: true).ConfigureAwait(false);
            if (scope is not { Dictionary: false } page) return null;
            var plan = await ResolveAsync(project, page.Input, page.Compilation, page.Options, selection, token)
                .ConfigureAwait(false);
            if (plan is null || agreed is not null && !agreed.Agrees(plan)) return null;
            agreed = plan;
        }
        return agreed;
    }

    private static async Task<Plan?> ResolveAsync(Project project, XamlFileInput input, Compilation compilation,
        GeneratorOptions options, TextSpan selection, CancellationToken token)
    {
        var capture = new WpfNativeBindingCompiler.CaptureDocument();
        var parser = WpfFrameworkProfile.Instance.CreateNativeParser(compilation, options, observer: capture);
        if (parser.Parse(input).Document is not { ClassFullName: { Length: > 0 } view } document ||
            capture.Document?.Root is not { } root) return null;
        var xml = new WpfBindingMigrationEdits(input.Text, root);
        var element = root.Descendants().FirstOrDefault(e => xml.TryGetOpeningTagSpan(e, out var tag) && tag.Contains(selection));
        if (element is null || element.AncestorsAndSelf().Any(e => capture.IgnoredNamespaces.Contains(e.Name.NamespaceName)))
            return null;
        var name = element.Attribute(XName.Get("Name", WpfXmlNamespaces.Xaml)) ?? element.Attribute("Name");
        if (name is null || !SyntaxFacts.IsValidIdentifier(name.Value) ||
            name.Value.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format) ||
            !xml.TryGetValueSpan(name, out var first, out var last) || last - first != name.Value.Length) return null;
        var selected = element.Attributes().FirstOrDefault(a => xml.TryGetValueSpan(a, out _, out var end) &&
            TextSpan.FromBounds(xml.NameStart(a), end + 1).Contains(selection));
        var tagNameEnd = xml.NameStart(element);
        while (tagNameEnd < input.Text.Length && !char.IsWhiteSpace(input.Text[tagNameEnd]) &&
               input.Text[tagNameEnd] is not ('/' or '>'))
            tagNameEnd++;
        if (selected is null && selection.End > tagNameEnd ||
            selected is not null && selected != name && selected.Name.NamespaceName.Length != 0) return null;

        // Reuse the compiler's lexical page walk. Names in a template, resource,
        // nested namescope or conditional branch aren't stable code-behind fields.
        var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), options.StrictMode, options.CSharpExpressionsEnabled,
            options.ImplicitCSharpExpressionsEnabled);
        var position = WpfBindingMigrationEdits.Position(element);
        INamedTypeSymbol? control = null;
        int matches = 0;
        WpfElementSource.VisitPageScope(context, (node, type, scope, conditional) =>
        {
            token.ThrowIfCancellationRequested();
            if (WpfRuntimeNameSemantics.Resolve(node, type, scope).Name != name.Value) return true;
            matches++;
            if (position == (node.Line, node.Column) && !conditional && node.FactoryMethod is null &&
                !node.PropertyAssignments.Any(p => p.Condition is not null)) control = type;
            return true;
        }, genericChildren: true);
        if (matches != 1 || control is null || !MatchesField(compilation.Assembly.GetTypeByMetadataName(view), name.Value, control) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var framework) ||
            framework is null || !TypeMemberFinder.IsSameOrDerivedFrom(control, framework) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", compilation, out var ui) || ui is null)
            return null;

        var page = XamlBindingNavigation.GetPage(input, compilation, options, project, token, includeExplanations: false);
        var attributes = element.Attributes().Where(a => a.Name.NamespaceName.Length == 0 && a != name).ToArray();
        var property = selected is null || selected == name ? null : selected.Name.LocalName;
        if (property is null)
        {
            var bound = attributes.Where(a => References(a).Any()).Take(2).ToArray();
            property = bound.Length == 1 && element.Attribute("Command") is null && element.Attribute("IsEnabled") is null
                ? bound[0].Name.LocalName : "IsEnabled";
        }
        if (property is "Command" or "Click") property = "IsEnabled";
        var field = WpfNativeStyleScope.FindDependencyProperty(control, property, context);
        // Do not put values, getter calls, user-supplied expressions or custom
        // static initializers into Watch. Only use built-in WPF registrations.
        if (field is null || !field.IsReadOnly ||
            !SymbolEqualityComparer.Default.Equals(field.ContainingAssembly, framework.ContainingAssembly) &&
            !SymbolEqualityComparer.Default.Equals(field.ContainingAssembly, ui.ContainingAssembly)) return null;
        var identifier = SyntaxFacts.GetKeywordKind(name.Value) == SyntaxKind.None ? name.Value : "@" + name.Value;
        var owner = field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var expression = $"global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Describe(this.{identifier}, {owner}.{field.Name}),nq";
        var links = ImmutableArray.CreateBuilder<Link>();
        foreach (var attribute in attributes.Where(a => a.Name.LocalName == property ||
            property == "IsEnabled" && a.Name.LocalName is "Command" or "Click"))
        {
            foreach (var reference in References(attribute))
            {
                if (XamlRelayCommand.Resolve(reference.Property, project, compilation, token) is { } command)
                {
                    if (command.Guard is { } guard) await AddAsync("CanExecute", guard).ConfigureAwait(false);
                    if (!reference.Span.Contains(selection))
                        await AddAsync("command handler", command.Execute).ConfigureAwait(false);
                }
                else if (!reference.Span.Contains(selection))
                    await AddAsync(attribute.Name.LocalName + " binding", reference.Property).ConfigureAwait(false);
            }
        }
        return new Plan(view, name.Value + "." + property, expression, links.ToImmutable());

        IEnumerable<WpfBindingPropertyReference> References(XAttribute attribute) =>
            xml.TryGetValueSpan(attribute, out var from, out var to)
                ? page.References.Where(r => r.Span.Start >= from && r.Span.End <= to)
                : Enumerable.Empty<WpfBindingPropertyReference>();

        async Task AddAsync(string role, ISymbol symbol)
        {
            if (links.Count < 5 &&
                await XamlBindingNavigation.DeclarationAsync(project, symbol, token).ConfigureAwait(false) is { } target &&
                !links.Any(link => link.Target.SameDeclaration(target))) links.Add(new Link(role, target));
        }
    }

    // An unsaved rename can bind this.Name to an old field or a user getter.
    // A design-time build may not yet have produced any field. In that case
    // use the compiler's proven page name and show the expression as a preview.
    private static bool MatchesField(INamedTypeSymbol? view, string name, INamedTypeSymbol control)
    {
        if (view is null) return true;
        var members = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(view)
            .Select(t => t.GetMembers(name)).FirstOrDefault(m => !m.IsEmpty);
        if (members.IsDefaultOrEmpty) return true;
        if (members.Length != 1 ||
            members[0] is not IFieldSymbol { IsStatic: false, Type: INamedTypeSymbol field } symbol ||
            !SymbolEqualityComparer.Default.Equals(symbol.ContainingType, view) ||
            symbol.DeclaringSyntaxReferences.Length != 1) return false;
        var path = symbol.DeclaringSyntaxReferences[0].SyntaxTree.FilePath;
        if (!path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase)) return false;
        return SymbolEqualityComparer.Default.Equals(field, control) ||
            control.IsGenericType && field.Name.StartsWith("__WXSG_Generic_", StringComparison.Ordinal) &&
            field.ContainingNamespace.ToDisplayString() == "TypedXaml.Wpf.Generated" &&
            SymbolEqualityComparer.Default.Equals(field.ContainingAssembly, view.ContainingAssembly) &&
            SymbolEqualityComparer.Default.Equals(field.BaseType, control);
    }
}
