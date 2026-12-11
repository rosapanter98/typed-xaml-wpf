using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>Lowers conditional content hosts to a stock WPF style and template trigger.</summary>
internal sealed class WpfNativeDeferredLoad
{
    private const string HostRequirement = "tx:ContentControl.Load requires a stock ContentControl inside a class-backed Native view.";
    private const string GuardRequirement = "tx:ContentControl.Load requires a direct tx:Bind to one public Boolean property on a typed, notifying DataContext.";
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly MarkupExpressionParser Parser = new();
    private readonly Dictionary<(int Line, int Column), Load> pending = new();
    private readonly List<Load> admitted = new();
    private readonly BindingContext context;

    internal WpfNativeDeferredLoad(XElement root, ImmutableHashSet<string> ignoredNamespaces, BindingContext context,
        CancellationToken cancellationToken)
    {
        this.context = context;
        foreach (var element in root.DescendantsAndSelf())
        {
            if (IsDeclaration(element.Name.NamespaceName, element.Name.LocalName))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsIgnored(element))
                    Report(element, "Use tx:ContentControl.Load as an attribute on a stock ContentControl.");
                continue;
            }

            var declarations = element.Attributes()
                .Where(attribute => IsDeclaration(attribute.Name.NamespaceName, attribute.Name.LocalName)).ToArray();
            if (declarations.Length == 0 || IsIgnored(element)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            var directive = declarations[0];
            if (declarations.Length != 1)
            {
                Report(declarations[1], "Specify tx:ContentControl.Load only once on the host.");
                continue;
            }
            if (!context.Document.IsClassBacked || element == root || element.Name != Wpf + "ContentControl")
            {
                Report(directive, HostRequirement);
                continue;
            }

            var templates = element.Elements(Wpf + "ContentControl.Template").ToArray();
            if (templates.Length != 1 ||
                templates[0].Elements().Count(child => !IsIgnored(child)) != 1 ||
                !templates[0].Elements(Wpf + "ControlTemplate").Any() ||
                HasDirectText(templates[0]))
            {
                Report(directive, "tx:ContentControl.Load requires one inline ControlTemplate in ContentControl.Template.");
                continue;
            }

            if (element.Attributes().Any(attribute => IsOwnedProperty(attribute.Name)) ||
                element.Elements().Any(child => child != templates[0] && !IsIgnored(child) &&
                    (!child.Name.LocalName.Contains(".") || IsOwnedProperty(child.Name))) ||
                HasDirectText(element))
            {
                Report(directive, "tx:ContentControl.Load owns the host's Style, Visibility, Template, and Content. Remove the conflicting value.");
                continue;
            }

            pending.Add(Position(element), new Load(directive, templates[0]));
        }

        bool IsIgnored(XElement element) => element.AncestorsAndSelf().Any(ancestor =>
            ancestor.Name.NamespaceName == WpfXmlNamespaces.BlendDesign || ignoredNamespaces.Contains(ancestor.Name.NamespaceName));
    }

    internal static bool IsDeclaration(string xmlNamespace, string memberName) =>
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace) && memberName is "ContentControl.Load" or "Load";

    internal ResolvedPropertyAssignment? Bind(XamlObjectNode node, INamedTypeSymbol? host, BindingContext scope)
    {
        var position = (node.Line, node.Column);
        if (!pending.TryGetValue(position, out var load)) return null;
        pending.Remove(position);
        if (host is null || node is { Condition: not null } or { Key: not null } or { FactoryMethod: not null } ||
            !node.ConstructorArguments.IsDefaultOrEmpty ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ContentControl", scope.Compilation, out var expected) ||
            !SymbolEqualityComparer.Default.Equals(host, expected))
        {
            Report(load.Directive, HostRequirement);
            return null;
        }

        var value = load.Directive.Value.Trim();
        if (!TryReadGuard(value, scope, out var compiledMarkup))
        {
            Report(load.Directive, GuardRequirement);
            return null;
        }

        var (line, column) = Position(load.Directive);
        var assignment = new XamlPropertyAssignment("Binding", "", compiledMarkup, false, line, column);
        if (!WpfCompiledBinding.TryBindNativeTrigger(assignment, host, scope, out var expression))
        {
            Report(load.Directive, GuardRequirement);
            return null;
        }

        admitted.Add(load);
        return new ResolvedPropertyAssignment("Binding", expression, null, null, line, column);
    }

    internal void ReportUnbound()
    {
        foreach (var load in pending.Values)
            Report(load.Directive, HostRequirement);
    }

    internal void Apply()
    {
        foreach (var load in admitted)
        {
            var host = load.Directive.Parent!;
            var prefix = host.GetPrefixOfNamespace(Wpf);
            var hostType = string.IsNullOrEmpty(prefix) ? "ContentControl" : prefix + ":ContentControl";
            var binding = new XAttribute("Binding", load.Directive.Value);
            NativeXamlSourceMap.CopyOrigin(load.Directive, binding);
            var templateSetter = new XElement(Wpf + "Setter", new XAttribute("Property", "Template"));
            var trigger = new XElement(Wpf + "DataTrigger", binding, new XAttribute("Value", "True"),
                VisibilitySetter("Visible"), templateSetter);
            var style = new XElement(Wpf + "Style", new XAttribute("TargetType", hostType),
                new XElement(Wpf + "Setter", new XAttribute("Property", "Template"),
                    new XElement(Wpf + "Setter.Value", new XElement(Xaml + "Null"))),
                VisibilitySetter("Collapsed"),
                new XElement(Wpf + "Style.Triggers", trigger));

            // Detach the original element before adding it to the setter. This
            // keeps its XML namespace declarations and authored line information.
            load.Template.ReplaceWith(new XElement(Wpf + "ContentControl.Style", style));
            load.Template.Name = Wpf + "Setter.Value";
            templateSetter.Add(load.Template);
            load.Directive.Remove();
        }

        static XElement VisibilitySetter(string value) =>
            new(Wpf + "Setter", new XAttribute("Property", "Visibility"), new XAttribute("Value", value));
    }

    private static bool TryReadGuard(string value, BindingContext scope, out string compiledMarkup)
    {
        compiledMarkup = string.Empty;
        if (scope.DataType is not { } model || !scope.CompiledBindingsAllowed ||
            !WpfCompiledBinding.IsReadSource(model, requiresNotifications: true, explicitSource: false) ||
            !WpfCompiledBinding.IsDirectMarker(value, scope) ||
            !Parser.TryParseMarkupExtension(value, out var markup) || markup.Arguments.Length != 1 ||
            markup.Arguments[0] is { IsNamed: true, Name: not "Path" })
            return false;

        var argument = markup.Arguments[0];
        var path = XamlQuotedValueSemantics.TrimAndUnquote(argument.RawValue ?? argument.Value).Trim();
        if (!WpfCompiledBinding.TryParsePath(path, out var names) || names.Length != 1 ||
            TypeMemberFinder.FindProperty(model, names[0]) is not { Type.SpecialType: SpecialType.System_Boolean } property ||
            !WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false))
            return false;

        // The generated trigger observes the guard even on a TwoWay or OneTime page.
        compiledMarkup = "{" + markup.Name + " " + path + ", Mode=OneWay}";
        return true;
    }

    private static bool HasDirectText(XElement element) =>
        element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value));

    private static bool IsOwnedProperty(XName name)
    {
        if (name.Namespace != XNamespace.None && name.Namespace != Wpf) return false;
        var local = name.LocalName;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(local, out _, out var property))
            local = property;
        return local is "Style" or "Visibility" or "Template" or "Content" or "ContentTemplate" or
            "ContentTemplateSelector" or "ContentStringFormat";
    }

    private void Report(XObject location, string message)
    {
        var (line, column) = Position(location);
        var diagnostic = new DiagnosticInfo("TX0218", message, context.Document.FilePath, line, column, true);
        context.Diagnostics.Add(diagnostic);
        if (location is XAttribute { Value.Length: > 0 } attribute)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, new XamlPropertyAssignment(
                attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value, true, line, column),
                new TextSpan(0, attribute.Value.Length));
    }

    private static (int Line, int Column) Position(XObject value)
    {
        var info = (IXmlLineInfo)value;
        return info.HasLineInfo() ? (info.LineNumber, info.LinePosition) : (1, 1);
    }

    private sealed record Load(XAttribute Directive, XElement Template);
}
