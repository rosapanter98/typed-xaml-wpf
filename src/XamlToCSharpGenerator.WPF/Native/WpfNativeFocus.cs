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
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Emission;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed class WpfNativeFocus
{
    private const string HostRequirement = "tx:Focus.When requires a FrameworkElement in an eager, class-backed Native view.";
    private const string GuardRequirement = "tx:Focus.When requires a direct tx:Bind to one public Boolean property on a typed, notifying DataContext.";

    private readonly BindingContext context;
    private readonly Dictionary<(int Line, int Column), XAttribute> pending = new();
    private readonly List<XAttribute> admitted = new();
    private string? attachedOwner;

    internal WpfNativeFocus(XElement root, ImmutableHashSet<string> ignoredNamespaces, BindingContext context,
        CancellationToken cancellationToken)
    {
        this.context = context;
        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isPropertyElement = IsDeclaration(element.Name.NamespaceName, element.Name.LocalName);
            var declarations = element.Attributes().Where(attribute =>
                IsDeclaration(attribute.Name.NamespaceName, attribute.Name.LocalName)).ToArray();
            if ((!isPropertyElement && declarations.Length == 0) || element.AncestorsAndSelf().Any(ancestor =>
                    ancestor.Name.NamespaceName == WpfXmlNamespaces.BlendDesign || ignoredNamespaces.Contains(ancestor.Name.NamespaceName)))
                continue;

            if (isPropertyElement)
            {
                Report(element, "Use tx:Focus.When as an attribute on a FrameworkElement.");
                continue;
            }
            if (declarations.Length != 1)
            {
                Report(declarations[1], "Specify tx:Focus.When only once on the element.");
                continue;
            }
            if (!context.Document.IsClassBacked)
            {
                Report(declarations[0], HostRequirement);
                continue;
            }
            pending.Add(Position(element), declarations[0]);
        }
    }

    private string AttachedOwner =>
        attachedOwner ??= "__WXSG_Focus_" + WpfNativeBindingCompiler.Identity(context.Document);

    internal static bool IsDeclaration(string xmlNamespace, string name) =>
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace) && name is "Focus.When" or "FocusWhen";

    internal ResolvedPropertyAssignment? Bind(XamlObjectNode node, INamedTypeSymbol? host, BindingContext scope, bool eager)
    {
        var position = (node.Line, node.Column);
        if (!pending.TryGetValue(position, out var directive)) return null;
        pending.Remove(position);

        if (!eager || host is null || node is not { Condition: null, Key: null, FactoryMethod: null } ||
            !node.ConstructorArguments.IsDefaultOrEmpty ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", scope.Compilation, out var frameworkElement) ||
            frameworkElement is null || !TypeMemberFinder.IsSameOrDerivedFrom(host, frameworkElement))
        {
            Report(directive, HostRequirement);
            return null;
        }

        var (line, column) = Position(directive);
        if (!WpfNativeBooleanGuard.TryRead(directive.Value.Trim(), scope, out var compiledMarkup) ||
            !WpfCompiledBinding.TryBindNativeTrigger(new XamlPropertyAssignment("Binding", "", compiledMarkup, false, line, column),
                host, scope, out var expression))
        {
            Report(directive, GuardRequirement);
            return null;
        }

        admitted.Add(directive);
        return new ResolvedPropertyAssignment("When", expression, null, null, line, column,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                PropertyFieldName: null, BindingKind: WpfCompiledBinding.BindingKind));
    }

    internal void ReportUnbound()
    {
        foreach (var directive in pending.Values)
            Report(directive, HostRequirement);
    }

    internal void Apply()
    {
        if (admitted.Count == 0) return;

        var property = XName.Get(AttachedOwner + ".When", "clr-namespace:" + context.Document.ClassNamespace);
        foreach (var directive in admitted)
        {
            var host = directive.Parent!;
            var replacement = new XAttribute(property, directive.Value);
            NativeXamlSourceMap.CopyOrigin(directive, replacement);
            directive.Remove();
            host.Add(replacement);
        }
    }

    internal string Emit() =>
        admitted.Count == 0 ? string.Empty : WpfNativeFocusEmitter.Emit(context.Document.ClassNamespace, AttachedOwner);

    private void Report(XObject location, string message)
    {
        var (line, column) = Position(location);
        var diagnostic = new DiagnosticInfo("TX0218", message, context.Document.FilePath, line, column, true);
        context.Diagnostics.Add(diagnostic);
        if (location is XAttribute { Value.Length: > 0 } attribute)
            context.RecordAttributeValueSpan?.Invoke(diagnostic,
                new XamlPropertyAssignment(attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value, true, line, column),
                new TextSpan(0, attribute.Value.Length));
    }

    private static (int Line, int Column) Position(XObject value)
    {
        var info = (IXmlLineInfo)value;
        return info.HasLineInfo() ? (info.LineNumber, info.LinePosition) : (1, 1);
    }
}
