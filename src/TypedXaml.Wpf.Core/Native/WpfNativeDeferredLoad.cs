using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Lowers conditional content hosts to a stock WPF style and template trigger.</summary>
internal sealed class WpfNativeDeferredLoad
{
    private const string HostRequirement = "tx:ContentControl.Load requires a stock ContentControl inside a class-backed Native view.";
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private readonly Dictionary<(int Line, int Column), Load> pending = new();
    private readonly List<Load> admitted = new();
    private readonly BindingContext context;

    private readonly WpfNativeControlFlow? flow;
    internal bool InheritsSource(XamlObjectNode node) => flow?.InheritsSource(node) == true;

    internal WpfNativeDeferredLoad(XElement root, ImmutableHashSet<string> ignoredNamespaces, BindingContext context,
        CancellationToken cancellationToken, WpfNativeControlFlow? flow)
    {
        this.context = context;
        this.flow = flow;
        foreach (var element in root.DescendantsAndSelf())
        {
            if (flow is not null && element.Annotation<WpfNativeControlFlow.Conditional>() is { } conditional)
            {
                pending.Add((conditional.Line, conditional.Column), new Load(conditional.Guard,
                    element.Element(Wpf + "ContentControl.Template")!, conditional.ElseContainer));
                continue;
            }
            if (flow is not null && element.Annotation<WpfNativeControlFlow.SwitchPlan>() is { } switchPlan)
            {
                pending.Add((switchPlan.Line, switchPlan.Column), new Load(switchPlan.Selector, null,
                    switchPlan.DefaultContainer, switchPlan.Cases, switchPlan.Exhaustive));
                continue;
            }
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

    internal ResolvedPropertyAssignment? Bind(XamlObjectNode node, INamedTypeSymbol? host, BindingContext scope,
        WpfNativeDirectBindingPlanner? direct)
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
        var (line, column) = Position(load.Directive);
        if (load.SwitchCases is not null)
        {
            if (load.Exhaustive && scope.NativePathQuery is { SupportsEditor38: false }) return null;
            var switchAssignment = new XamlPropertyAssignment("Binding", "", value, false, line, column);
            if (!WpfCompiledBinding.TryBindNativeTrigger(switchAssignment, host, scope, out var switchExpr, out var valueType))
            {
                Report(load.Directive, "tx:Switch Value requires a valid typed binding on a typed DataContext.");
                return null;
            }
            var enumType = valueType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : valueType;
            // With a converter, the cases compare with its result instead.
            var enumMembers = enumType?.TypeKind == TypeKind.Enum && !HasConverter(value)
                ? new HashSet<string>(enumType.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Select(f => f.Name), StringComparer.Ordinal)
                : null;
            var coverage = load.Exhaustive && enumMembers is not null && enumType is INamedTypeSymbol checkedType
                ? WpfEnumSwitchCases.Coverage.Create(checkedType) : null;
            if (scope.NativePathQuery is { Members: { } queryMembers, ProbeMember: { } marker } query &&
                load.SwitchCases.Any(branch => branch.Value == marker))
            {
                if (enumMembers is not null)
                {
                    var used = new HashSet<string>(load.SwitchCases.Where(b => b.Value != marker).Select(b => b.Value), StringComparer.Ordinal);
                    if (coverage is not null)
                        foreach (var name in used) coverage.Include(name);
                    foreach (var member in enumMembers)
                        if (!used.Contains(member) && coverage?.Covers(member) != true &&
                            member.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                            queryMembers.Add(member);
                }
                return null;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var branch in load.SwitchCases)
            {
                if (!seen.Add(branch.Value))
                {
                    Report(branch.IsAttribute, $"Duplicate tx:Case Is=\"{branch.Value}\" inside tx:Switch.");
                    return null;
                }
                if (enumMembers is not null && !enumMembers.Contains(branch.Value))
                {
                    Report(branch.IsAttribute, $"tx:Case Is=\"{branch.Value}\" is not a valid member of enum {enumType!.Name}.");
                    return null;
                }
                if (coverage?.Include(branch.Value) is { } alias)
                {
                    Report(branch.IsAttribute, $"tx:Case Is=\"{branch.Value}\" has the same enum value as \"{alias}\". Keep one branch per value.");
                    return null;
                }
            }
            if (coverage?.Missing() is { IsEmpty: false } missing && enumType is INamedTypeSymbol named)
            {
                var names = string.Join(", ", missing.Select(field => field.Name));
                var diagnostic = new DiagnosticInfo("TX0245",
                    $"tx:Switch does not cover all named values of {named.Name}. Add tx:Case for {names}.",
                    context.Document.FilePath, line, column, IsError: false);
                context.Diagnostics.Add(diagnostic);
                context.RecordAttributeValueSpan?.Invoke(diagnostic, switchAssignment,
                    new TextSpan(0, load.Directive.Value.Length));
                scope.NativePathQuery?.RecordMissingCases?.Invoke(line, column, named, missing);
            }
            else if (load.SwitchCases.Count == 0)
            {
                Report(load.Directive, "tx:Switch requires at least one tx:Case branch.");
                return null;
            }
            admitted.Add(load);
            return new ResolvedPropertyAssignment("Binding", switchExpr, null, null, line, column);
        }

        var beforeGuard = context.Diagnostics.Count;
        if (WpfExpressionBinding.TryReadCondition(value, out var code, requireShorthand: true))
        {
            if (scope.NativePathQuery is { SupportsEditor38: false }) return null;
            var condition = new XamlPropertyAssignment(load.Directive.Name.LocalName, "", load.Directive.Value, false, line, column);
            if (direct?.TryConditionalGuard(load.Directive, host, condition, code, scope) == true)
            {
                AdmitConditional(load with { DirectGuard = true }, beforeGuard);
                return null;
            }
            if (!scope.CompiledBindingsAllowed || !WpfExpressionBinding.TryBindDeclarativeTrigger(condition, scope, code, out var guard))
            {
                ReportGuard(load.Directive);
                return null;
            }
            AdmitConditional(load, beforeGuard);
            return new ResolvedPropertyAssignment("Binding", guard, null, null, line, column);
        }

        if (!WpfNativeBooleanGuard.TryRead(value, scope, out var compiledMarkup, out var property))
        {
            ReportGuard(load.Directive);
            return null;
        }

        var assignment = new XamlPropertyAssignment("Binding", "", compiledMarkup, false, line, column);
        if (!WpfCompiledBinding.TryBindNativeTrigger(assignment, host, scope, out var expression))
        {
            ReportGuard(load.Directive);
            return null;
        }

        // Navigate using the authored argument. The synthetic OneWay binding has different offsets.
        if (scope.NativePathQuery?.RecordPathProperty is { } record && property is not null)
            record(assignment with { Value = load.Directive.Value }, 0, 1, property);
        AdmitConditional(load, beforeGuard);
        return new ResolvedPropertyAssignment("Binding", expression, null, null, line, column);
    }

    private void AdmitConditional(Load load, int beforeGuard)
    {
        admitted.Add(load);
        // Mark only validated branches. A nested template owns its own lifetime.
        if (context.Diagnostics.Count != beforeGuard || load.Directive.Name.LocalName is not ("When" or "Load")) return;
        load.Template!.AddAnnotation(load);
        load.ElseContainer?.AddAnnotation(load);
    }

    internal void CheckPendingEdit(XamlObjectNode node, XamlPropertyAssignment text, INamedTypeSymbol? owner,
        BindingContext scope, WpfNativeMarkupRewriter markupRewriter)
    {
        if (admitted.Count == 0 || text is not { XmlNamespace.Length: 0, IsAttached: false, Condition: null } ||
            owner is not { Name: "TextBox", ContainingAssembly.Name: "PresentationFramework" } ||
            !markupRewriter.AttributeIndex.TryGetValue((text.Line, text.Column), out var matches) || matches.Length != 1 ||
            matches[0].Parent is not { } editor || editor.Name != Wpf + "TextBox") return;

        var readOnly = editor.Attribute("IsReadOnly") ?? editor.Attribute("TextBox.IsReadOnly") ??
            editor.Attribute("TextBoxBase.IsReadOnly");
        if (readOnly is not null && (!bool.TryParse(readOnly.Value, out var value) || value)) return;
        if (editor.Attribute("Style") is not null ||
            editor.Elements().Any(e => e.Name.LocalName.EndsWith(".IsReadOnly", StringComparison.Ordinal) ||
                e.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal))) return;

        Load? branch = null;
        foreach (var element in editor.AncestorsAndSelf())
        {
            if (element.Attributes().Any(a => !a.IsNamespaceDeclaration && BlocksInput(a.Name.LocalName, a.Value)) ||
                element.Elements().Any(p => p.Name.LocalName.Contains('.') && !p.HasElements &&
                    BlocksInput(p.Name.LocalName, p.Value))) return;
            if (branch is not null) continue;
            if (element.Name == Wpf + "ControlTemplate")
            {
                branch = element.Parent?.Annotation<Load>();
                if (branch is null) return;
            }
            if (element.Name.LocalName is "DataTemplate" or "HierarchicalDataTemplate" or "ResourceDictionary" or "Style" ||
                element.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)) return;

            bool BlocksInput(string member, string raw)
            {
                var dot = member.LastIndexOf('.');
                var name = dot < 0 ? member : member.Substring(dot + 1);
                return name switch
                {
                    "Visibility" => raw.Trim() is "Hidden" or "Collapsed",
                    "IsEnabled" => bool.TryParse(raw, out var enabled) && !enabled,
                    "Focusable" when element == editor => bool.TryParse(raw, out var focusable) && !focusable,
                    "IsTextReadOnly" when member == "Form.IsTextReadOnly" => bool.TryParse(raw, out var locked) && locked,
                    _ => false
                };
            }
        }
        if (branch is null) return;

        // The ordinary compiler has already checked the target and source writer.
        // TextBox.Text uses TwoWay and LostFocus when the options are Default.
        if (!WpfCompiledBinding.IsDirectMarker(text.Value, scope, out var markup) ||
            markup.NamedArguments.ContainsKey("Debounce")) return;
        string? Option(string name, string? inherited) => markup.NamedArguments.TryGetValue(name, out var raw)
            ? XamlQuotedValueSemantics.TrimAndUnquote(raw).Trim() : inherited;
        if (Option("Mode", scope.NativeBindingDefaults.Mode) is not (null or "Default" or "TwoWay" or "OneWayToSource"))
            return;
        var trigger = Option("UpdateSourceTrigger", scope.NativeBindingDefaults.UpdateSourceTrigger);
        if (trigger is not (null or "Default" or "LostFocus" or "Explicit")) return;
        if (markupRewriter.TypedResources?.FindAuthoredImplicitStyle(node, owner) is not null) return;

        var directive = branch.Directive.Name.LocalName == "When" ? "tx:If" : "tx:Load";
        var issue = trigger == "Explicit"
            ? "before the explicit source update. Commit the text first or use Visibility to preserve the editor."
            : "before the text is committed on focus loss. Use UpdateSourceTrigger=PropertyChanged for immediate updates or Visibility to preserve the editor.";
        var diagnostic = new DiagnosticInfo("TX0246", directive + " can remove this TextBox " + issue,
            context.Document.FilePath, text.Line, text.Column, IsError: false);
        context.Diagnostics.Add(diagnostic);
        context.RecordAttributeValueSpan?.Invoke(diagnostic, text, new TextSpan(0, text.Value.Length));
    }

    private static bool HasConverter(string value) => new MarkupExpressionParser().TryParseMarkupExtension(value, out var markup) &&
        markup.Arguments.Any(argument => argument is { IsNamed: true, Name: "Converter" or "StringFormat" });

    internal void ReportUnbound()
    {
        foreach (var load in pending.Values)
            Report(load.Directive, HostRequirement);
    }

    internal void Apply(string directGuardProperty)
    {
        foreach (var load in admitted)
        {
            var host = load.Directive.Parent!;
            var prefix = host.GetPrefixOfNamespace(Wpf);
            var hostType = string.IsNullOrEmpty(prefix) ? "ContentControl" : prefix + ":ContentControl";

            if (load.SwitchCases is not null)
            {
                var switchBaseSetter = new XElement(Wpf + "Setter", new XAttribute("Property", "Template"));
                if (load.ElseContainer is not null)
                {
                    var defaultTemplate = load.ElseContainer.Elements().Single();
                    defaultTemplate.Remove();
                    load.ElseContainer.Remove();
                    switchBaseSetter.Add(new XElement(Wpf + "Setter.Value", defaultTemplate));
                }
                else
                {
                    switchBaseSetter.Add(new XElement(Wpf + "Setter.Value", new XElement(Xaml + "Null")));
                }

                var switchStyle = new XElement(Wpf + "Style", new XAttribute("TargetType", hostType), switchBaseSetter);
                if (load.ElseContainer is null)
                    switchStyle.Add(VisibilitySetter("Collapsed"));

                var triggers = new XElement(Wpf + "Style.Triggers");
                foreach (var branch in load.SwitchCases)
                {
                    var caseTemplate = branch.Container.Elements().Single();
                    caseTemplate.Remove();
                    branch.Container.Remove();
                    var caseTrigger = new XElement(Wpf + "DataTrigger",
                        new XAttribute("Binding", load.Directive.Value),
                        new XAttribute("Value", branch.Value));
                    if (load.ElseContainer is null)
                        caseTrigger.Add(VisibilitySetter("Visible"));
                    caseTrigger.Add(new XElement(Wpf + "Setter", new XAttribute("Property", "Template"),
                        new XElement(Wpf + "Setter.Value", caseTemplate)));
                    triggers.Add(caseTrigger);
                }
                if (triggers.HasElements) switchStyle.Add(triggers);
                host.AddFirst(new XElement(Wpf + "ContentControl.Style", switchStyle));
                load.Directive.Remove();
                continue;
            }

            var binding = load.DirectGuard
                ? new XAttribute("Property", directGuardProperty)
                : new XAttribute("Binding", load.Directive.Value);
            NativeXamlSourceMap.CopyOrigin(load.Directive, binding);
            var templateSetter = new XElement(Wpf + "Setter", new XAttribute("Property", "Template"));
            var trigger = new XElement(Wpf + (load.DirectGuard ? "Trigger" : "DataTrigger"), binding, new XAttribute("Value", "True"));
            if (load.ElseContainer is null)
                trigger.Add(VisibilitySetter("Visible"));
            trigger.Add(templateSetter);

            var baseTemplateSetter = new XElement(Wpf + "Setter", new XAttribute("Property", "Template"));
            if (load.ElseContainer is not null)
            {
                var elseTemplate = load.ElseContainer.Elements().Single();
                elseTemplate.Remove();
                load.ElseContainer.Remove();
                baseTemplateSetter.Add(new XElement(Wpf + "Setter.Value", elseTemplate));
            }
            else
            {
                baseTemplateSetter.Add(new XElement(Wpf + "Setter.Value", new XElement(Xaml + "Null")));
            }

            var style = new XElement(Wpf + "Style", new XAttribute("TargetType", hostType), baseTemplateSetter);
            if (load.ElseContainer is null)
                style.Add(VisibilitySetter("Collapsed"));
            style.Add(new XElement(Wpf + "Style.Triggers", trigger));

            // Detach the original element before adding it to the setter. This
            // keeps its XML namespace declarations and authored line information.
            load.Template!.ReplaceWith(new XElement(Wpf + "ContentControl.Style", style));
            load.Template.Name = Wpf + "Setter.Value";
            templateSetter.Add(load.Template);
            load.Directive.Remove();
        }

        static XElement VisibilitySetter(string value) =>
            new(Wpf + "Setter", new XAttribute("Property", "Visibility"), new XAttribute("Value", value));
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

    private void ReportGuard(XAttribute directive)
    {
        var name = directive.Name.LocalName == "When" ? "tx:If When" : "tx:" + directive.Name.LocalName;
        Report(directive, name + " requires a direct tx:Bind to one public Boolean property or a Boolean {= ...} expression on a typed, notifying DataContext.");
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

    private sealed record Load(XAttribute Directive, XElement? Template, XElement? ElseContainer = null,
        List<WpfNativeControlFlow.SwitchCase>? SwitchCases = null, bool Exhaustive = false, bool DirectGuard = false);
}
