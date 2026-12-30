using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeControlFlow
{
    private static readonly XNamespace XamlNs = WpfXmlNamespaces.Xaml;
    private readonly Dictionary<(int Line, int Column), MatchPlan> pendingMatches = new();
    private readonly List<MatchPlan> admittedMatches = new();
    private readonly Dictionary<(int Line, int Column), INamedTypeSymbol> resolvedMatchBranchTypes = new();
    private readonly HashSet<(int Line, int Column)> failedMatchBranches = new();
    private readonly HashSet<(int Line, int Column)> matchDefaultTemplates = new();
    private int nextMatchIndex;

    private sealed class MatchBranch(
        XAttribute typeAttribute,
        string typeName,
        XElement template,
        int templateLine,
        int templateColumn,
        ImmutableDictionary<string, string>? xmlNamespaces)
    {
        internal XAttribute TypeAttribute { get; } = typeAttribute;
        internal string TypeName { get; } = typeName;
        internal XElement Template { get; } = template;
        internal int TemplateLine { get; } = templateLine;
        internal int TemplateColumn { get; } = templateColumn;
        internal ImmutableDictionary<string, string>? XmlNamespaces { get; } = xmlNamespaces;
        internal INamedTypeSymbol? ResolvedType { get; set; }
    }

    private sealed class MatchPlan(
        int index,
        XElement host,
        XAttribute source,
        XElement resources,
        List<MatchBranch> branches,
        XElement? defaultTemplate)
    {
        internal int Index { get; } = index;
        internal XElement Host { get; } = host;
        internal XAttribute Source { get; } = source;
        internal XElement Resources { get; } = resources;
        internal List<MatchBranch> Branches { get; } = branches;
        internal XElement? DefaultTemplate { get; } = defaultTemplate;
    }

    private XamlObjectNode NormalizeMatch(
        XamlDocumentModel document,
        XamlObjectNode node,
        XElement element,
        XAttribute source,
        int sourceLine,
        int sourceColumn,
        bool implicitProperties,
        ImmutableArray<DiagnosticInfo>.Builder diagnostics)
    {
        if (!node.PropertyElements.IsEmpty ||
            element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
            return Fail("tx:Match accepts only tx:When and optional tx:Default children.");

        if (element.Attributes().Any(a => !a.IsNamespaceDeclaration && a != source &&
            (WpfNativeDeferredLoad.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName) ||
             WpfNativeInlineStateSetters.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName, implicitProperties) ||
             HostPropertyName(a) is "Template" or "Style" or "Visibility" or "Content" or "ContentTemplate" or
                 "ContentTemplateSelector" or "ContentStringFormat")))
            return Fail("Remove conflicting host properties or use an explicit WPF control.");

        var branches = new List<MatchBranch>();
        XElement? defaultTemplate = null;
        (int Line, int Column)? defaultPos = null;
        var templateNodes = ImmutableArray.CreateBuilder<XamlObjectNode>();

        foreach (var child in element.Elements().ToArray())
        {
            var childPos = WpfBindingMigrationEdits.Position(child);
            var childNode = node.ChildObjects.FirstOrDefault(c => (c.Line, c.Column) == childPos);
            if (child.Name == Tx + "When")
            {
                var typeAttr = child.Attribute("Type");
                if (typeAttr is null || string.IsNullOrWhiteSpace(typeAttr.Value) ||
                    child.Attributes().Any(a => !a.IsNamespaceDeclaration && a != typeAttr) ||
                    child.Elements().Count() != 1 ||
                    child.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) ||
                    childNode is null || childNode.ChildObjects.Length != 1 || !childNode.PropertyElements.IsEmpty)
                    return Fail("tx:When requires a Type attribute and exactly one visual child.");

                var whenVisual = child.Elements().Single();
                PreserveNamespaces(child, whenVisual);
                whenVisual.Remove();
                var whenTemplate = new XElement(Wpf + "DataTemplate", whenVisual);
                child.Remove();

                branches.Add(new MatchBranch(typeAttr, typeAttr.Value.Trim(), whenTemplate,
                    childNode.Line, childNode.Column, childNode.XmlNamespaces));
                templateNodes.Add(SyntheticTemplate(childNode));
            }
            else if (child.Name == Tx + "Default")
            {
                if (defaultTemplate is not null)
                    return Fail("Specify at most one tx:Default branch.");
                if (child.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
                    child.Elements().Count() != 1 ||
                    child.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) ||
                    childNode is null || childNode.ChildObjects.Length != 1 || !childNode.PropertyElements.IsEmpty)
                    return Fail("tx:Default requires exactly one visual child and no attributes.");

                var defaultVisual = child.Elements().Single();
                PreserveNamespaces(child, defaultVisual);
                defaultVisual.Remove();
                defaultTemplate = new XElement(Wpf + "DataTemplate", defaultVisual);
                defaultPos = (childNode.Line, childNode.Column);
                child.Remove();

                templateNodes.Add(SyntheticTemplate(childNode));
            }
            else
            {
                return Fail("tx:Match accepts only tx:When and optional tx:Default children.");
            }
        }

        if (branches.Count == 0)
            return Fail("tx:Match requires at least one tx:When branch.");

        element.Name = Wpf + "ContentControl";
        var resources = new XElement(Wpf + "ContentControl.Resources");
        foreach (var branch in branches)
            resources.Add(branch.Template);
        if (defaultTemplate is not null)
            resources.Add(defaultTemplate);
        element.Add(resources);

        var matchIndex = nextMatchIndex++;
        pendingMatches[(node.Line, node.Column)] = new MatchPlan(matchIndex, element, source, resources, branches, defaultTemplate);
        if (defaultPos is { } def)
            matchDefaultTemplates.Add(def);

        return node with
        {
            XmlTypeName = "ContentControl",
            XmlNamespace = WpfXmlNamespaces.Presentation,
            ChildObjects = ImmutableArray<XamlObjectNode>.Empty,
            PropertyAssignments = node.PropertyAssignments
                .Where(p => p.Line != sourceLine || p.Column != sourceColumn)
                .ToImmutableArray(),
            PropertyElements = ImmutableArray.Create(new XamlPropertyElement("ContentControl.Template",
                WpfXmlNamespaces.Presentation, templateNodes.ToImmutable(), sourceLine, sourceColumn))
        };

        XamlObjectNode SyntheticTemplate(XamlObjectNode branchNode) => new(
            WpfXmlNamespaces.Presentation, "DataTemplate", null, null, null, null,
            null, null, ImmutableArray<string>.Empty, null, ImmutableArray<XamlObjectNode>.Empty, null,
            ImmutableArray<XamlPropertyAssignment>.Empty, ImmutableArray.Create(branchNode.ChildObjects[0]),
            ImmutableArray<XamlPropertyElement>.Empty, branchNode.Line, branchNode.Column)
        {
            XmlNamespaces = branchNode.XmlNamespaces ?? node.XmlNamespaces
        };

        XamlObjectNode Fail(string reason)
        {
            diagnostics.Add(new DiagnosticInfo("TX0218", "tx:Match " + reason,
                document.FilePath, node.Line, node.Column, true));
            return node;
        }
    }

    internal ResolvedPropertyAssignment? BindMatch(XamlObjectNode node, INamedTypeSymbol? host, BindingContext scope)
    {
        var position = (node.Line, node.Column);
        if (!pendingMatches.TryGetValue(position, out var plan)) return null;

        if (host is null || node is { Condition: not null } or { Key: not null } or { FactoryMethod: not null } ||
            !node.ConstructorArguments.IsDefaultOrEmpty ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ContentControl", scope.Compilation, out var expected) ||
            !SymbolEqualityComparer.Default.Equals(host, expected))
        {
            pendingMatches.Remove(position);
            MarkFailed(plan);
            ReportMatch(scope, plan.Source, "tx:Match requires an inline child of a class-backed WPF view.");
            return null;
        }

        var value = plan.Source.Value.Trim();
        var (line, column) = WpfBindingMigrationEdits.Position(plan.Source);
        var diagnosticsBefore = scope.Diagnostics.Count;
        var matchAssignment = new XamlPropertyAssignment("Binding", "", value, false, line, column);
        if (!WpfCompiledBinding.TryBindNativeTrigger(matchAssignment, host, scope, out var matchExpr, out var rawValueType))
        {
            pendingMatches.Remove(position);
            MarkFailed(plan);
            if (scope.Diagnostics.Count == diagnosticsBefore)
                ReportMatch(scope, plan.Source, "tx:Match Value requires a valid typed binding on a typed DataContext.");
            return null;
        }

        pendingMatches.Remove(position);
        var hasConverter = HasConverter(value, scope);
        var compilation = (CSharpCompilation)scope.Compilation;
        var unwrappedValueType = UnwrapNullable(rawValueType);

        var priorTypes = new List<INamedTypeSymbol>(plan.Branches.Count);
        var hasError = false;

        foreach (var branch in plan.Branches)
        {
            var branchScope = scope.WithXmlNamespaces(branch.XmlNamespaces);
            var resolved = ResolveMatchBranchType(branch.TypeName, branchScope);
            if (resolved is null)
            {
                ReportMatch(scope, branch.TypeAttribute, $"Cannot resolve tx:When Type=\"{branch.TypeName}\" inside tx:Match.");
                failedMatchBranches.Add((branch.TemplateLine, branch.TemplateColumn));
                hasError = true;
                continue;
            }
            if (InvalidMatchTypeReason(compilation, resolved) is { } reason)
            {
                ReportMatch(scope, branch.TypeAttribute, $"tx:When Type=\"{branch.TypeName}\" {reason}");
                failedMatchBranches.Add((branch.TemplateLine, branch.TemplateColumn));
                hasError = true;
                continue;
            }

            resolvedMatchBranchTypes[(branch.TemplateLine, branch.TemplateColumn)] = resolved;

            if (!hasConverter && unwrappedValueType is not null && !CanEverMatch(compilation, unwrappedValueType, resolved))
            {
                ReportMatch(scope, branch.TypeAttribute,
                    $"tx:When Type=\"{branch.TypeName}\" is incompatible with tx:Match Value type '{unwrappedValueType.Name}'.");
                hasError = true;
                continue;
            }

            var shadowed = false;
            foreach (var earlier in priorTypes)
            {
                if (SymbolEqualityComparer.Default.Equals(resolved, earlier))
                {
                    ReportMatch(scope, branch.TypeAttribute, $"Duplicate tx:When Type=\"{branch.TypeName}\" inside tx:Match.");
                    shadowed = true;
                    break;
                }
                if (IsAssignableTo(compilation, resolved, earlier) ||
                    (!hasConverter && unwrappedValueType is not null && IsAssignableTo(compilation, unwrappedValueType, earlier)))
                {
                    ReportMatch(scope, branch.TypeAttribute,
                        $"Unreachable tx:When Type=\"{branch.TypeName}\" inside tx:Match because broader type '{earlier.Name}' appeared earlier.");
                    shadowed = true;
                    break;
                }
            }
            if (shadowed)
            {
                hasError = true;
                continue;
            }

            branch.ResolvedType = resolved;
            priorTypes.Add(resolved);
        }

        if (hasError)
            return null;

        admittedMatches.Add(plan);
        return new ResolvedPropertyAssignment(
            "Match" + plan.Index.ToString(CultureInfo.InvariantCulture),
            matchExpr,
            null,
            null,
            line,
            column,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(
                FrameworkId: "WPF",
                PropertyOwnerTypeName: null,
                PropertyFieldName: null,
                BindingKind: WpfCompiledBinding.BindingKind));
    }

    internal bool TryGetMatchBranchScope(
        XamlObjectNode node,
        BindingContext inherited,
        BindingContext current,
        out BindingContext scoped,
        out INamedTypeSymbol? branchType)
    {
        var position = (node.Line, node.Column);
        if (resolvedMatchBranchTypes.TryGetValue(position, out var resolved))
        {
            branchType = resolved;
            scoped = current.WithDataType(resolved).WithCompiledBindings();
            return true;
        }
        if (failedMatchBranches.Contains(position))
        {
            branchType = null;
            scoped = current.WithDataType(null, MissingDataTypeReason.InvalidDeclaration);
            return true;
        }
        if (matchDefaultTemplates.Contains(position))
        {
            branchType = null;
            scoped = current.WithDataType(inherited.DataType, inherited.MissingTypeReason).WithCompiledBindings();
            return true;
        }
        branchType = null;
        scoped = current;
        return false;
    }

    internal void ReportUnbound(BindingContext scope)
    {
        foreach (var plan in pendingMatches.Values)
            ReportMatch(scope, plan.Source, "tx:Match requires an inline child of a class-backed WPF view.");
    }

    private void ApplyMatches(XamlDocumentModel? document, int? previewLine)
    {
        if (admittedMatches.Count == 0) return;

        var owner = document is null ? null : MatchAttachedOwner(document);
        var clrNamespace = document is null ? string.Empty : "clr-namespace:" + document.ClassNamespace;

        foreach (var plan in admittedMatches)
        {
            var host = plan.Host;
            if (host.Attribute("Focusable") is null)
                host.SetAttributeValue("Focusable", "False");

            if (previewLine is { } targetLine)
            {
                plan.Source.Remove();
                var previewTemplate = SelectPreviewTemplate(plan, targetLine);
                var previewVisual = previewTemplate.Elements().FirstOrDefault();
                plan.Resources.Remove();
                if (previewVisual is not null)
                {
                    previewVisual.Remove();
                    host.Add(previewVisual);
                }
                continue;
            }

            if (host.Document?.Root is { } root && root.GetPrefixOfNamespace(clrNamespace) is null)
            {
                var prefix = FindUnusedPrefix(root, "__wxsg");
                root.SetAttributeValue(XNamespace.Xmlns + prefix, clrNamespace);
            }

            var property = XName.Get(owner + ".Match" + plan.Index.ToString(CultureInfo.InvariantCulture), clrNamespace);
            var replacement = new XAttribute(property, plan.Source.Value);
            NativeXamlSourceMap.CopyOrigin(plan.Source, replacement);
            plan.Source.Remove();
            host.Add(replacement);

            for (var i = 0; i < plan.Branches.Count; i++)
                plan.Branches[i].Template.SetAttributeValue(XamlNs + "Key", MatchBranchKey(plan.Index, i));
            if (plan.DefaultTemplate is not null)
                plan.DefaultTemplate.SetAttributeValue(XamlNs + "Key", MatchDefaultKey(plan.Index));
        }
    }

    internal string Emit(XamlDocumentModel document, bool isDesignerPreview)
    {
        if (isDesignerPreview || admittedMatches.Count == 0)
            return string.Empty;

        var owner = MatchAttachedOwner(document);
        var sb = new StringBuilder();
        sb.AppendLine("#nullable disable");
        var hasNamespace = !string.IsNullOrEmpty(document.ClassNamespace);
        var indent = hasNamespace ? "    " : string.Empty;
        if (hasNamespace)
        {
            var escapedNs = string.Join(".", document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
            sb.Append("namespace ").AppendLine(escapedNs);
            sb.AppendLine("{");
        }

        sb.Append(indent).Append("public static class ").AppendLine(owner);
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    private static readonly object UnsetValue = new object();");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private sealed class MatchState");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        internal int Branch = int.MinValue;");
        sb.Append(indent).AppendLine("        internal object[] BranchViews;");
        sb.Append(indent).AppendLine("        internal bool HooksAttached;");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.ContentControl, MatchState> States =");
        sb.Append(indent).AppendLine("        new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.ContentControl, MatchState>();");

        foreach (var plan in admittedMatches)
        {
            var idx = plan.Index.ToString(CultureInfo.InvariantCulture);
            var propName = "Match" + idx;
            var slotCount = (plan.Branches.Count + 1).ToString(CultureInfo.InvariantCulture);
            sb.AppendLine();
            sb.Append(indent).Append("    public static readonly global::System.Windows.DependencyProperty ").Append(propName).AppendLine("Property =");
            sb.Append(indent).Append("        global::System.Windows.DependencyProperty.RegisterAttached(\"").Append(propName)
                .Append("\", typeof(object), typeof(").Append(owner).AppendLine("),");
            sb.Append(indent).Append("            new global::System.Windows.PropertyMetadata(UnsetValue, On").Append(propName).AppendLine("Changed));");
            sb.AppendLine();
            sb.Append(indent).Append("    public static object Get").Append(propName)
                .Append("(global::System.Windows.Controls.ContentControl host) => host.GetValue(").Append(propName).AppendLine("Property);");
            sb.AppendLine();
            sb.Append(indent).Append("    public static void Set").Append(propName)
                .Append("(global::System.Windows.Controls.ContentControl host, object value) => host.SetValue(").Append(propName).AppendLine("Property, value);");
            sb.AppendLine();
            sb.Append(indent).Append("    private static void On").Append(propName)
                .AppendLine("Changed(global::System.Windows.DependencyObject owner, global::System.Windows.DependencyPropertyChangedEventArgs args)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        if (!(owner is global::System.Windows.Controls.ContentControl host))");
            sb.Append(indent).AppendLine("            return;");
            sb.Append(indent).AppendLine("        if (!host.IsInitialized)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).Append("            host.Initialized -= On").Append(propName).AppendLine("Initialized;");
            sb.Append(indent).Append("            host.Initialized += On").Append(propName).AppendLine("Initialized;");
            sb.Append(indent).AppendLine("            return;");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).Append("        Apply").Append(propName).AppendLine("(host, args.NewValue);");
            sb.Append(indent).AppendLine("    }");
            sb.AppendLine();
            sb.Append(indent).Append("    private static void On").Append(propName)
                .AppendLine("Initialized(object sender, global::System.EventArgs args)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        var host = (global::System.Windows.Controls.ContentControl)sender;");
            sb.Append(indent).Append("        host.Initialized -= On").Append(propName).AppendLine("Initialized;");
            sb.Append(indent).Append("        Apply").Append(propName).Append("(host, host.GetValue(").Append(propName).AppendLine("Property));");
            sb.Append(indent).AppendLine("    }");
            sb.AppendLine();
            sb.Append(indent).Append("    private static void On").Append(propName)
                .AppendLine("Loaded(object sender, global::System.Windows.RoutedEventArgs args)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        var host = (global::System.Windows.Controls.ContentControl)sender;");
            sb.Append(indent).AppendLine("        MatchState state;");
            sb.Append(indent).AppendLine("        if (!States.TryGetValue(host, out state) || state.Branch != int.MinValue)");
            sb.Append(indent).AppendLine("            return;");
            sb.Append(indent).Append("        Apply").Append(propName).Append("(host, host.GetValue(").Append(propName).AppendLine("Property));");
            sb.Append(indent).AppendLine("    }");
            sb.AppendLine();
            sb.Append(indent).Append("    private static void Apply").Append(propName)
                .AppendLine("(global::System.Windows.Controls.ContentControl host, object value)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        if (global::System.Object.ReferenceEquals(value, UnsetValue) ||");
            sb.Append(indent).AppendLine("            global::System.Object.ReferenceEquals(value, global::System.Windows.Data.BindingOperations.DisconnectedSource) ||");
            sb.Append(indent).AppendLine("            global::System.Object.ReferenceEquals(host.DataContext, global::System.Windows.Data.BindingOperations.DisconnectedSource))");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            ClearMatch(host, false);");
            sb.Append(indent).AppendLine("            return;");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).AppendLine("        var state = States.GetOrCreateValue(host);");
            sb.Append(indent).AppendLine("        if (!state.HooksAttached)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            state.HooksAttached = true;");
            sb.Append(indent).AppendLine("            host.Unloaded += OnHostUnloaded;");
            sb.Append(indent).Append("            host.Loaded += On").Append(propName).AppendLine("Loaded;");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).AppendLine("        int branch;");
            sb.Append(indent).AppendLine("        string key;");
            for (var i = 0; i < plan.Branches.Count; i++)
            {
                var typeDisplay = plan.Branches[i].ResolvedType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var key = MatchBranchKey(plan.Index, i);
                sb.Append(indent).Append(i == 0 ? "        if (value is " : "        else if (value is ")
                    .Append(typeDisplay).AppendLine(")");
                sb.Append(indent).AppendLine("        {");
                sb.Append(indent).Append("            branch = ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
                sb.Append(indent).Append("            key = \"").Append(key).AppendLine("\";");
                sb.Append(indent).AppendLine("        }");
            }
            sb.Append(indent).AppendLine("        else");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            branch = -1;");
            sb.Append(indent).Append("            key = ")
                .Append(plan.DefaultTemplate is not null ? "\"" + MatchDefaultKey(plan.Index) + "\"" : "null")
                .AppendLine(";");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).Append("        ApplyBranch(host, state, branch, ").Append(slotCount).AppendLine(", key, value);");
            sb.Append(indent).AppendLine("    }");
        }

        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static void OnHostUnloaded(object sender, global::System.Windows.RoutedEventArgs args)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (sender is global::System.Windows.Controls.ContentControl host)");
        sb.Append(indent).AppendLine("            ClearMatch(host, true);");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static void ClearMatch(global::System.Windows.Controls.ContentControl host, bool releasePool)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        MatchState state;");
        sb.Append(indent).AppendLine("        if (!States.TryGetValue(host, out state))");
        sb.Append(indent).AppendLine("            return;");
        sb.Append(indent).AppendLine("        var previousBranch = state.Branch;");
        sb.Append(indent).AppendLine("        var previousContent = host.Content;");
        sb.Append(indent).AppendLine("        if (previousBranch != int.MinValue)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            state.Branch = int.MinValue;");
        sb.Append(indent).AppendLine("            host.Content = null;");
        sb.Append(indent).AppendLine("            if (previousBranch >= 0 && !global::System.Object.ReferenceEquals(host.Content, previousContent))");
        sb.Append(indent).AppendLine("                SetMatchedDataContext(previousContent, null);");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        if (state.Branch == int.MinValue)");
        sb.Append(indent).AppendLine("            DetachBranchViews(state, releasePool);");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static void DetachBranchViews(MatchState state, bool releasePool)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        var views = state.BranchViews;");
        sb.Append(indent).AppendLine("        if (views == null)");
        sb.Append(indent).AppendLine("            return;");
        sb.Append(indent).AppendLine("        for (var i = 1; i < views.Length; i++)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var view = views[i];");
        sb.Append(indent).AppendLine("            if (view != null)");
        sb.Append(indent).AppendLine("                SetMatchedDataContext(view, null);");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        if (releasePool)");
        sb.Append(indent).AppendLine("            state.BranchViews = null;");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static void ApplyBranch(global::System.Windows.Controls.ContentControl host, MatchState state, int branch, int slotCount, string key, object value)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (state.Branch == branch)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (branch >= 0)");
        sb.Append(indent).AppendLine("                SetMatchedDataContext(host.Content, value);");
        sb.Append(indent).AppendLine("            return;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        var previousBranch = state.Branch;");
        sb.Append(indent).AppendLine("        var previousContent = host.Content;");
        sb.Append(indent).AppendLine("        state.Branch = branch;");
        sb.Append(indent).AppendLine("        if (key == null)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            host.Content = null;");
        sb.Append(indent).AppendLine("            if (previousBranch >= 0 && !global::System.Object.ReferenceEquals(host.Content, previousContent))");
        sb.Append(indent).AppendLine("                SetMatchedDataContext(previousContent, null);");
        sb.Append(indent).AppendLine("            return;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        var canPool = host.ContentTemplate == null && host.ContentTemplateSelector == null;");
        sb.Append(indent).AppendLine("        var slot = branch + 1;");
        sb.Append(indent).AppendLine("        object content = null;");
        sb.Append(indent).AppendLine("        if (canPool)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var views = state.BranchViews;");
        sb.Append(indent).AppendLine("            if (views != null && (uint)slot < (uint)views.Length)");
        sb.Append(indent).AppendLine("                content = views[slot];");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        if (content == null)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var template = host.Resources[key] as global::System.Windows.DataTemplate;");
        sb.Append(indent).AppendLine("            if (template == null)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                host.Content = null;");
        sb.Append(indent).AppendLine("                if (previousBranch >= 0 && !global::System.Object.ReferenceEquals(host.Content, previousContent))");
        sb.Append(indent).AppendLine("                    SetMatchedDataContext(previousContent, null);");
        sb.Append(indent).AppendLine("                if (!canPool)");
        sb.Append(indent).AppendLine("                    DetachBranchViews(state, true);");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            content = template.LoadContent();");
        sb.Append(indent).AppendLine("            if (state.Branch != branch)");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            if (canPool && IsPoolableContent(content))");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                var views = state.BranchViews;");
        sb.Append(indent).AppendLine("                if (views == null || views.Length < slotCount)");
        sb.Append(indent).AppendLine("                {");
        sb.Append(indent).AppendLine("                    var resized = new object[slotCount];");
        sb.Append(indent).AppendLine("                    if (views != null)");
        sb.Append(indent).AppendLine("                        global::System.Array.Copy(views, resized, views.Length);");
        sb.Append(indent).AppendLine("                    views = resized;");
        sb.Append(indent).AppendLine("                    state.BranchViews = views;");
        sb.Append(indent).AppendLine("                }");
        sb.Append(indent).AppendLine("                views[slot] = content;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        if (branch >= 0)");
        sb.Append(indent).AppendLine("            SetMatchedDataContext(content, value);");
        sb.Append(indent).AppendLine("        if (state.Branch != branch)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (branch >= 0 && !global::System.Object.ReferenceEquals(host.Content, content))");
        sb.Append(indent).AppendLine("                SetMatchedDataContext(content, null);");
        sb.Append(indent).AppendLine("            return;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        host.Content = content;");
        sb.Append(indent).AppendLine("        if (previousBranch >= 0 && !global::System.Object.ReferenceEquals(host.Content, previousContent))");
        sb.Append(indent).AppendLine("            SetMatchedDataContext(previousContent, null);");
        sb.Append(indent).AppendLine("        if (!canPool)");
        sb.Append(indent).AppendLine("            DetachBranchViews(state, true);");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static bool IsPoolableContent(object content)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        return content is global::System.Windows.FrameworkElement ||");
        sb.Append(indent).AppendLine("            content is global::System.Windows.FrameworkContentElement;");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static void SetMatchedDataContext(object content, object value)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (content is global::System.Windows.FrameworkElement element)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (!global::System.Object.ReferenceEquals(element.DataContext, value))");
        sb.Append(indent).AppendLine("                element.DataContext = value;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("        else if (content is global::System.Windows.FrameworkContentElement contentElement)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (!global::System.Object.ReferenceEquals(contentElement.DataContext, value))");
        sb.Append(indent).AppendLine("                contentElement.DataContext = value;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
        if (hasNamespace)
            sb.AppendLine("}");

        return sb.ToString();
    }

    private void MarkFailed(MatchPlan plan)
    {
        foreach (var branch in plan.Branches)
            failedMatchBranches.Add((branch.TemplateLine, branch.TemplateColumn));
    }

    private static XElement SelectPreviewTemplate(MatchPlan plan, int targetLine)
    {
        foreach (var branch in plan.Branches)
            if (ContainsLine(branch.Template, targetLine))
                return branch.Template;
        if (plan.DefaultTemplate is not null && ContainsLine(plan.DefaultTemplate, targetLine))
            return plan.DefaultTemplate;
        return plan.Branches[0].Template;

        static bool ContainsLine(XElement element, int line) =>
            element.Descendants().Any(e => e is IXmlLineInfo info && info.HasLineInfo() && info.LineNumber == line);
    }

    private static string MatchAttachedOwner(XamlDocumentModel document) =>
        "__WXSG_ControlFlow_" + WpfNativeBindingCompiler.Identity(document);

    private static string MatchBranchKey(int matchIndex, int branchIndex) =>
        "__tx_match_" + matchIndex.ToString(CultureInfo.InvariantCulture) + "_" + branchIndex.ToString(CultureInfo.InvariantCulture);

    private static string MatchDefaultKey(int matchIndex) =>
        "__tx_match_" + matchIndex.ToString(CultureInfo.InvariantCulture) + "_default";

    private static INamedTypeSymbol? ResolveMatchBranchType(string typeToken, BindingContext context)
    {
        var trimmed = XamlTypeTokenSemantics.TrimGlobalQualifier(typeToken.Trim());
        if (trimmed.Length == 0) return null;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(trimmed, ':', out var prefix, out var xmlTypeName))
        {
            if (!context.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace))
                return null;
            return TypeResolver.ResolveTypeSymbol(xmlNamespace, xmlTypeName, ImmutableArray<string>.Empty, context);
        }
        return TypeResolver.ResolveTypeToken(trimmed, context) as INamedTypeSymbol;
    }

    private static string? InvalidMatchTypeReason(Compilation compilation, INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error || WpfTypeObjectBinder.HasOpenTypeParameters(type))
            return "must be a closed type.";
        if (type.SpecialType == SpecialType.System_Void) return "cannot be System.Void.";
        if (type.IsStatic) return "cannot be a static class.";
        if (type.IsRefLikeType) return "cannot be a ref struct.";
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return "cannot be Nullable<T>; match the underlying type instead.";
        // The emitted control-flow helper is a separate top-level class.
        if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            return "is inaccessible from the generated match helper.";
        return null;
    }

    private static ITypeSymbol? UnwrapNullable(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    private static bool IsAssignableTo(CSharpCompilation compilation, ITypeSymbol from, ITypeSymbol to)
    {
        // Match tests the existing boxed value. Variance applies, numeric and
        // user-defined conversions would require changing the value first.
        var conversion = compilation.ClassifyConversion(from, to);
        return conversion.IsIdentity || conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing);
    }

    internal static bool CanEverMatch(CSharpCompilation compilation, ITypeSymbol source, INamedTypeSymbol target)
    {
        if (source.TypeKind == TypeKind.Dynamic)
            return true;
        if (IsAssignableTo(compilation, target, source) || IsAssignableTo(compilation, source, target))
            return true;
        if (source is ITypeParameterSymbol typeParam)
        {
            // A struct-constrained argument may be an enum, boxed as System.Enum at the match host.
            if (typeParam.HasValueTypeConstraint && target.IsReferenceType &&
                target.TypeKind != TypeKind.Interface && target.SpecialType != SpecialType.System_Enum)
                return false;
            if (typeParam.HasReferenceTypeConstraint && target.IsValueType)
                return false;
            foreach (var constraint in typeParam.ConstraintTypes)
                if (!CanEverMatch(compilation, constraint, target)) return false;
            return true;
        }
        var sourceIsInterface = source.TypeKind == TypeKind.Interface;
        var targetIsInterface = target.TypeKind == TypeKind.Interface;
        if (sourceIsInterface && targetIsInterface)
            return true;
        if (sourceIsInterface)
            return !target.IsSealed && target.TypeKind == TypeKind.Class;
        if (targetIsInterface)
            return !source.IsSealed && source.TypeKind == TypeKind.Class;
        return false;
    }

    private static bool HasConverter(string value, BindingContext scope)
    {
        var parser = new MarkupExpressionParser();
        if (!parser.TryParseMarkupExtension(value, out var markup) ||
            !markup.NamedArguments.TryGetValue("Converter", out var converter))
            return false;

        // The trigger binder already validated the option. An explicit x:Null leaves the source type intact.
        return !parser.TryParseMarkupExtension(XamlQuotedValueSemantics.TrimAndUnquote(converter), out var nested) ||
            WpfMarkupExtensionSemantics.Classify(nested.Name, scope) != XamlMarkupExtensionKind.Null;
    }

    private static void ReportMatch(BindingContext context, XObject location, string message)
    {
        var (line, column) = WpfBindingMigrationEdits.Position(location);
        var diagnostic = new DiagnosticInfo("TX0218", message, context.Document.FilePath, line, column, true);
        context.Diagnostics.Add(diagnostic);
        if (location is XAttribute { Value.Length: > 0 } attribute)
            context.RecordAttributeValueSpan?.Invoke(diagnostic,
                new XamlPropertyAssignment(attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value, false, line, column),
                new TextSpan(0, attribute.Value.Length));
    }
}
