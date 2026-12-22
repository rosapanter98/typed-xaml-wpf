using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    // Store notification paths as additional sources in the existing reverse graph.
    // All reads of the same prefix share one weak listener (Customer, Customer.Address).
    private sealed class NestedDependencies(
        Dictionary<string, ITypeSymbol> roots,
        Dictionary<string, string> aliases,
        HashSet<INamedTypeSymbol> reactiveOwners,
        INamedTypeSymbol? inpc,
        INamedTypeSymbol? incc)
    {
        private sealed class Node(string method, INamedTypeSymbol type)
        {
            internal readonly string Method = method;
            internal readonly INamedTypeSymbol Type = type;
            internal readonly HashSet<string> Members = new(StringComparer.Ordinal);
        }

        private readonly Dictionary<string, Node> nodes = new(StringComparer.Ordinal);
        internal readonly HashSet<string> RootNames = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, HashSet<string>> ItemMembers = new(StringComparer.Ordinal);
        internal IEnumerable<string> Sources => nodes.SelectMany(kv => kv.Value.Members.Select(m => kv.Key + "." + m))
            .Concat(ItemMembers.SelectMany(kv => kv.Value.Select(m => kv.Key + "[]." + m)));

        internal void Collect(SyntaxNode body, HashSet<string> references)
        {
            foreach (var id in body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                // Rows.Count depends on Rows, not on a local Count property.
                if (id.Parent is MemberBindingExpressionSyntax ||
                    id.Parent is MemberAccessExpressionSyntax access && access.Name == id && access.Expression is not ThisExpressionSyntax)
                    continue;
                var name = id.Identifier.ValueText;
                references.Add(name);
                if (aliases.TryGetValue(name, out var canonical)) name = canonical;
                if (!roots.ContainsKey(name)) continue;
                ExpressionSyntax current = id.Parent is MemberAccessExpressionSyntax self && self.Name == id ? self : id;
                var path = name;
                while (true)
                {
                    // A conditional access nests the rest of the path in WhenNotNull.
                    if (current.Parent is ConditionalAccessExpressionSyntax optional && optional.Expression == current)
                    {
                        current = optional.WhenNotNull;
                        // Conditional and ordinary accesses can alternate in either order.
                        while (current is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax)
                            current = current is MemberAccessExpressionSyntax next
                                ? next.Expression
                                : ((ConditionalAccessExpressionSyntax)current).Expression;
                        if (current is not MemberBindingExpressionSyntax binding) break;
                        path += "." + binding.Name.Identifier.ValueText;
                    }
                    else if (current.Parent is MemberAccessExpressionSyntax member && member.Expression == current)
                    {
                        current = member;
                        path += "." + member.Name.Identifier.ValueText;
                    }
                    else if (current.Parent is PostfixUnaryExpressionSyntax postfix)
                    {
                        current = postfix;
                        continue;
                    }
                    else break;
                }
                if (path != name) AddPath(path, references);
            }
        }

        internal void CollectExplicit(ISymbol member, HashSet<string> references, SourceProductionContext output)
        {
            foreach (var attr in member.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != "TypedXaml.Wpf.DependsOnAttribute") continue;
                var path = attr.ConstructorArguments.FirstOrDefault().Value as string;
                if (path != null && path.Contains("[]"))
                {
                    if (AddItemPath(path, references)) continue;
                    output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, attr.ApplicationSyntaxReference?.GetSyntax(output.CancellationToken).GetLocation(),
                        $"[DependsOn] path '{path}' on '{member.Name}' must use Collection[].Property with a notifying collection and a readable property on a notifying item."));
                    continue;
                }
                if (path != null && AddPath(path, references)) continue;
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, attr.ApplicationSyntaxReference?.GetSyntax(output.CancellationToken).GetLocation(),
                    $"[DependsOn] path '{path}' on '{member.Name}' must name a reactive property or an observable property path rooted in one."));
            }
        }

        private bool AddItemPath(string path, HashSet<string> references)
        {
            var split = path.IndexOf("[].", StringComparison.Ordinal);
            if (split < 1) return false;
            var root = path.Substring(0, split);
            var property = path.Substring(split + 3);
            if (!roots.TryGetValue(root, out var collection) || !collection.IsReferenceType ||
                !collection.AllInterfaces.Contains(incc, SymbolEqualityComparer.Default)) return false;
            var sequences = collection.AllInterfaces.Where(i =>
                i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ToArray();
            if (sequences.Length != 1 || sequences[0].TypeArguments[0] is not INamedTypeSymbol item ||
                !item.IsReferenceType || ReadableProperty(item, property) is null ||
                (!item.AllInterfaces.Contains(inpc, SymbolEqualityComparer.Default) && !reactiveOwners.Contains(item.OriginalDefinition)))
                return false;

            if (!ItemMembers.TryGetValue(root, out var members))
                ItemMembers.Add(root, members = new HashSet<string>(StringComparer.Ordinal));
            members.Add(property);
            references.Add(root);
            references.Add(path);
            return true;
        }

        private bool AddPath(string path, HashSet<string> references)
        {
            var parts = path.Split('.');
            var prefix = parts[0];
            if (!roots.TryGetValue(prefix, out var current)) return false;
            references.Add(prefix);
            for (int i = 1; i < parts.Length; i++)
            {
                var member = parts[i];
                if (current is not INamedTypeSymbol type || !type.IsReferenceType) return false;
                // ObservableCollection also raises PropertyChanged for Count. The collection
                // subscription already covers that notification and handles view lifetimes.
                if (type.AllInterfaces.Contains(incc, SymbolEqualityComparer.Default))
                    return i == 1 && parts.Length == 2 && member == "Count";
                if (!type.AllInterfaces.Contains(inpc, SymbolEqualityComparer.Default) &&
                    !SymbolEqualityComparer.Default.Equals(type, inpc) &&
                    !reactiveOwners.Contains(type.OriginalDefinition)) return false;
                var next = ReadableProperty(type, member);
                if (next == null) return false;
                if (!nodes.TryGetValue(prefix, out var node))
                {
                    if (i == 1) RootNames.Add(prefix);
                    nodes.Add(prefix, node = new Node(i == 1 ? "__Track" + prefix : "__TrackHop" + nodes.Count, type));
                }
                node.Members.Add(member);
                current = next;
                prefix += "." + member;
                references.Add(prefix);
            }
            return true;
        }

        private ITypeSymbol? ReadableProperty(INamedTypeSymbol owner, string name)
        {
            for (var current = owner; current != null; current = current.BaseType)
            {
                foreach (var p in current.GetMembers(name).OfType<IPropertySymbol>())
                    if (!p.IsStatic && !p.IsIndexer && p.GetMethod?.DeclaredAccessibility == Accessibility.Public)
                        return p.Type;
                // Other generated [State] members do not appear as properties until the next compilation.
                if (reactiveOwners.Contains(current.OriginalDefinition))
                    foreach (var f in current.GetMembers().OfType<IFieldSymbol>())
                        if (DerivePropertyName(f.Name) == name && f.GetAttributes().Any(a =>
                            a.AttributeClass?.ToDisplayString() is "TypedXaml.Wpf.ObservableAttribute" or "TypedXaml.Wpf.StateAttribute"))
                            return f.Type;
            }
            return null;
        }

        internal void Emit(StringBuilder sb, bool view, Dictionary<string, List<string>> dependents,
            Dictionary<string, List<CommandInfo>> commands)
        {
            const string manager = "global::System.ComponentModel.PropertyChangedEventManager";
            foreach (var item in nodes)
            {
                var node = item.Value;
                var slot = node.Method + "Source";
                var handler = node.Method + "Changed";
                var type = node.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(Signature);
                sb.AppendLine($"    private global::System.ComponentModel.INotifyPropertyChanged? {slot};");
                sb.AppendLine($"    private void {node.Method}(object? value)");
                sb.AppendLine("    {");
                if (view && RootNames.Contains(item.Key))
                {
                    sb.AppendLine("        __EnsureReactiveSourceHook();");
                    sb.AppendLine("        if (__reactiveDetached) value = null;");
                }
                sb.AppendLine("        var next = value as global::System.ComponentModel.INotifyPropertyChanged;");
                sb.AppendLine($"        if (ReferenceEquals(next, {slot})) return;");
                sb.AppendLine($"        if ({slot} is {{ }} old) {manager}.RemoveHandler(old, {handler}, string.Empty);");
                sb.AppendLine($"        {slot} = next;");
                sb.AppendLine($"        if (next != null) {manager}.AddHandler(next, {handler}, string.Empty);");
                foreach (var member in node.Members)
                    if (nodes.TryGetValue(item.Key + "." + member, out var child))
                        sb.AppendLine($"        {child.Method}(next is {type} row{member} ? row{member}.@{member} : null);");
                sb.AppendLine("    }");
                sb.AppendLine($"    private void {handler}(object? sender, global::System.ComponentModel.PropertyChangedEventArgs e)");
                sb.AppendLine("    {");
                sb.AppendLine($"        if (!ReferenceEquals(sender, {slot})) return;");
                var paths = node.Members.Select(m => item.Key + "." + m).ToArray();
                foreach (var member in node.Members)
                    if (nodes.TryGetValue(item.Key + "." + member, out var child))
                        sb.AppendLine($"        if ((string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == \"{member}\") && sender is {type} row{member}) {child.Method}(row{member}.@{member});");
                // Empty property names mean "all". Invalidate a dependent only once even
                // if it reads several members of the same object.
                foreach (var prop in paths.SelectMany(p => dependents[p]).Distinct())
                    sb.AppendLine($"        if ({When(p => dependents[p].Contains(prop))}) OnPropertyChanged(nameof(@{prop}));");
                foreach (var command in paths.SelectMany(p => commands[p]).Distinct())
                    sb.AppendLine($"        if ({When(p => commands[p].Contains(command))}) __cmd_{command.PropertyName}?.RaiseCanExecuteChanged();");
                sb.AppendLine("    }");

                string When(Func<string, bool> match) => "string.IsNullOrEmpty(e.PropertyName)" +
                    string.Concat(paths.Where(match).Select(p => $" || e.PropertyName == \"{p.Substring(item.Key.Length + 1)}\""));
            }
        }
    }
}
