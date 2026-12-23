using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    // Invert the actual generated notifications, including indirect reads and explicit [DependsOn] paths.
    private static void EmitRefreshDetails(StringBuilder sb, Dictionary<string, List<string>> dependents,
        Dictionary<string, List<CommandInfo>> commands, InheritedState inherited)
    {
        var notifications = dependents.Keys.Where(source => inherited.CanFollow || !inherited.Names.Contains(source))
            .OrderBy(source => source, StringComparer.Ordinal)
            .SelectMany(source => dependents[source].Select(member => (Member: member, Source: source, Guard: false))
                .Concat(commands[source].Select(cmd => (Member: cmd.PropertyName, Source: source, Guard: true))));
        foreach (var group in notifications.GroupBy(item => (item.Member, item.Guard)))
        {
            var member = group.Key.Member;
            var label = group.Key.Guard ? member + ".CanExecute" : member;
            var message = label + " refreshes on changes to " + string.Join(", ", group.Select(item => item.Source)) + ".";
            sb.Append("[global::TypedXaml.Wpf.GeneratedRefreshAttribute(")
                .Append(SymbolDisplay.FormatLiteral(member, true)).Append(", ")
                .Append(SymbolDisplay.FormatLiteral(message, true)).AppendLine(")]");
        }
    }

    // Store notification paths as additional sources in the existing reverse graph.
    // All reads of the same prefix share one weak listener (Customer, Customer.Address).
    private sealed class NestedDependencies(
        INamedTypeSymbol owner,
        InheritedState inherited,
        Dictionary<string, ITypeSymbol> roots,
        Dictionary<string, string> aliases,
        HashSet<INamedTypeSymbol> reactiveOwners,
        HashSet<string> commandNames,
        INamedTypeSymbol? inpc,
        INamedTypeSymbol? incc,
        INamedTypeSymbol? validationAttribute,
        INamedTypeSymbol boolType)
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

        // Members with a [DependsOn] that a computed property or guard uses.
        internal readonly HashSet<ISymbol> Used = new(SymbolEqualityComparer.Default);

        // Follows a getter or guard into the instance methods that it calls.
        internal void Collect(ISymbol member, HashSet<string> references, HashSet<string> untracked, SourceProductionContext output) =>
            Collect(member, references, untracked, output, new HashSet<ISymbol>(SymbolEqualityComparer.Default));

        private void Collect(ISymbol member, HashSet<string> references, HashSet<string> untracked, SourceProductionContext output,
            HashSet<ISymbol> visited)
        {
            if (!visited.Add(member)) return;
            var first = Used.Add(member);
            foreach (var body in Bodies(member, output.CancellationToken))
            {
                foreach (var id in Collect(body, references, untracked))
                {
                    var name = id.Identifier.ValueText;
                    foreach (var target in Declared(name, id.Parent is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax } ? owner.BaseType : owner))
                        if (target is IMethodSymbol { MethodKind: MethodKind.Ordinary, IsStatic: false } method)
                            Collect(method, references, untracked, output, visited);
                        else if (IsUntracked(target) && !(id.Parent is AssignmentExpressionSyntax assignment && assignment.Left == id))
                            untracked.Add(name);
                }
            }
            CollectExplicit(member, references, first ? output : null);
        }

        // Overloads can sit at several levels. Any other member hides the levels below it.
        private static IEnumerable<ISymbol> Declared(string name, INamedTypeSymbol? start)
        {
            var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var current = start; current is not null && current.DeclaringSyntaxReferences.Length != 0; current = current.BaseType)
            {
                var fixedMember = false;
                foreach (var member in current.GetMembers(name))
                {
                    fixedMember |= member is not IMethodSymbol;
                    if (member is IMethodSymbol { OverriddenMethod: { } replaced }) overridden.Add(replaced.OriginalDefinition);
                    if (!overridden.Contains(member.OriginalDefinition)) yield return member;
                }
                if (fixedMember) yield break;
            }
        }

        // A partial member keeps its body on the implementing declaration.
        internal static IEnumerable<SyntaxNode> Bodies(ISymbol member, System.Threading.CancellationToken token)
        {
            var declarations = member.DeclaringSyntaxReferences.Select(r => r.GetSyntax(token));
            if (member is IMethodSymbol { PartialImplementationPart: { } implementation })
                declarations = declarations.Concat(implementation.DeclaringSyntaxReferences.Select(r => r.GetSyntax(token)));
            else if (member is IPropertySymbol && declarations.OfType<PropertyDeclarationSyntax>().Any(p => p.Modifiers.Any(SyntaxKind.PartialKeyword)))
                declarations = member.ContainingType.DeclaringSyntaxReferences.Select(r => r.GetSyntax(token)).OfType<TypeDeclarationSyntax>()
                    .SelectMany(type => type.Members).OfType<PropertyDeclarationSyntax>()
                    .Where(p => p.Identifier.ValueText == member.Name && p.ExplicitInterfaceSpecifier is null && !p.Modifiers.Any(SyntaxKind.StaticKeyword));
            return declarations.Select(GetterBody).Where(body => body is not null).Distinct()!;
        }

        // Nothing announces a change to a plain mutable field or automatic property.
        private bool IsUntracked(ISymbol member) => !member.IsStatic && !IsState(member) && member switch
        {
            IFieldSymbol field => !field.IsConst && !field.IsReadOnly,
            IPropertySymbol { IsIndexer: false, SetMethod.IsInitOnly: false } property => !roots.ContainsKey(property.Name) &&
                property.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is PropertyDeclarationSyntax { AccessorList: { } accessors } syntax &&
                    !syntax.Modifiers.Any(SyntaxKind.PartialKeyword) &&
                    accessors.Accessors.All(a => a.Body is null && a.ExpressionBody is null)),
            _ => false
        };

        internal static SyntaxNode? GetterBody(SyntaxNode syntax) => syntax switch
        {
            PropertyDeclarationSyntax { ExpressionBody: { } expression } => expression.Expression,
            PropertyDeclarationSyntax property => property.AccessorList?.Accessors.FirstOrDefault(a =>
                a.IsKind(SyntaxKind.GetAccessorDeclaration) && (a.Body is not null || a.ExpressionBody is not null)),
            MethodDeclarationSyntax method => (SyntaxNode?)method.ExpressionBody?.Expression ?? method.Body,
            _ => null
        };

        // Parameters and locals can share a name with a field.
        private static List<(string Name, Microsoft.CodeAnalysis.Text.TextSpan Scope)> Locals(SyntaxNode body)
        {
            var locals = new List<(string, Microsoft.CodeAnalysis.Text.TextSpan)>();
            if (body.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method)
                foreach (var parameter in method.ParameterList.Parameters) locals.Add((parameter.Identifier.ValueText, body.Span));
            foreach (var node in body.DescendantNodes())
            {
                var name = node switch
                {
                    ParameterSyntax parameter => parameter.Identifier,
                    VariableDeclaratorSyntax variable => variable.Identifier,
                    SingleVariableDesignationSyntax designation => designation.Identifier,
                    ForEachStatementSyntax loop => loop.Identifier,
                    CatchDeclarationSyntax caught => caught.Identifier,
                    FromClauseSyntax from => from.Identifier,
                    LetClauseSyntax let => let.Identifier,
                    JoinClauseSyntax join => join.Identifier,
                    _ => default
                };
                if (name.ValueText is not { Length: > 0 } text) continue;
                var scope = node is ForEachStatementSyntax ? node : node.Ancestors().TakeWhile(n => n != body).FirstOrDefault(n => n is BlockSyntax or
                    ForStatementSyntax or ForEachStatementSyntax or SwitchSectionSyntax or CatchClauseSyntax or QueryExpressionSyntax or
                    AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax) ?? body;
                locals.Add((text, scope.Span));
            }
            return locals;
        }

        private List<SimpleNameSyntax> Collect(SyntaxNode body, HashSet<string> references, HashSet<string> untracked)
        {
            var reads = new List<SimpleNameSyntax>();
            var locals = Locals(body);
            foreach (var id in body.DescendantNodesAndSelf(node => node is not InvocationExpressionSyntax
                { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }).OfType<SimpleNameSyntax>())
            {
                // Rows.Count depends on Rows, not on a local Count property.
                var qualified = id.Parent is MemberAccessExpressionSyntax access && access.Name == id;
                if (id.Parent is MemberBindingExpressionSyntax || qualified &&
                    ((MemberAccessExpressionSyntax)id.Parent!).Expression is not (ThisExpressionSyntax or BaseExpressionSyntax))
                    continue;
                var name = id.Identifier.ValueText;
                if (!qualified && locals.Any(local => local.Name == name && local.Scope.Contains(id.Span))) continue;
                if (id is GenericNameSyntax)
                {
                    if (qualified || id.Parent is InvocationExpressionSyntax) reads.Add(id);
                    continue;
                }
                references.Add(name);
                reads.Add(id);
                if (inherited.Fields.TryGetValue(name, out var baseProperty)) references.Add(baseProperty);
                if (aliases.TryGetValue(name, out var canonical)) name = canonical;
                var rooted = roots.ContainsKey(name);
                var foreign = rooted ? null : inherited.Type(baseProperty ?? name);
                if (!rooted && foreign is null && !commandNames.Contains(name)) continue;
                ExpressionSyntax current = id.Parent is MemberAccessExpressionSyntax self && self.Name == id ? self : id;
                var path = name;
                while (true)
                {
                    // A conditional access nests the rest of the path in WhenNotNull.
                    if (current.Parent is ConditionalAccessExpressionSyntax optional && optional.Expression == current)
                    {
                        current = optional.WhenNotNull;
                        // Conditional, ordinary and null-forgiving accesses can alternate in any order.
                        while (current is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax or PostfixUnaryExpressionSyntax)
                            current = current switch
                            {
                                MemberAccessExpressionSyntax next => next.Expression,
                                ConditionalAccessExpressionSyntax cond => cond.Expression,
                                PostfixUnaryExpressionSyntax postfix => postfix.Operand,
                                _ => current
                            };
                        if (current is not MemberBindingExpressionSyntax binding) break;
                        path += "." + binding.Name.Identifier.ValueText;
                    }
                    // A pattern after ?. applies to the entire conditional expression.
                    else if (current.Parent is ConditionalAccessExpressionSyntax completed && completed.WhenNotNull == current)
                        current = completed;
                    else if (current.Parent is ParenthesizedExpressionSyntax grouped)
                        current = grouped;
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
                if (rooted)
                {
                    if (path != name) AddPath(path, references);
                    switch (current.Parent)
                    {
                        case IsPatternExpressionSyntax test when test.Expression == current:
                            AddPattern(path, test.Pattern, references);
                            break;
                        case SwitchExpressionSyntax choice when choice.GoverningExpression == current:
                            foreach (var arm in choice.Arms) AddPattern(path, arm.Pattern, references);
                            break;
                        case SwitchStatementSyntax choice when choice.Expression == current:
                            foreach (var label in choice.Sections.SelectMany(s => s.Labels).OfType<CasePatternSwitchLabelSyntax>())
                                AddPattern(path, label.Pattern, references);
                            break;
                    }
                }
                // Only the class that owns the property can subscribe to what it holds.
                else if (path != name && (foreign is null || Announces(foreign, path.Split('.')[1]))) untracked.Add(path);
            }
            return reads;
        }

        private bool Announces(ITypeSymbol type, string member) => type is INamedTypeSymbol { IsReferenceType: true } named &&
            (SymbolEqualityComparer.Default.Equals(named, incc) || named.AllInterfaces.Contains(incc, SymbolEqualityComparer.Default) ||
             (reactiveOwners.Contains(named.OriginalDefinition) || named.AllInterfaces.Contains(inpc, SymbolEqualityComparer.Default)) &&
             ReadableProperty(named, member) is not null);

        // Person is { Name: "x", Address.City: "y" } reads Person.Name and Person.Address.City.
        private void AddPattern(string path, PatternSyntax pattern, HashSet<string> references)
        {
            switch (pattern)
            {
                case ParenthesizedPatternSyntax inner: AddPattern(path, inner.Pattern, references); break;
                case UnaryPatternSyntax not: AddPattern(path, not.Pattern, references); break;
                case BinaryPatternSyntax both:
                    AddPattern(path, both.Left, references);
                    AddPattern(path, both.Right, references);
                    break;
                case RecursivePatternSyntax { PropertyPatternClause: { } clause }:
                    foreach (var part in clause.Subpatterns)
                    {
                        if (part.ExpressionColon?.Expression is not { } member) continue;
                        var subPath = string.Concat(member.DescendantTokens().Select(t => t.ValueText));
                        if (subPath.Length == 0) continue;
                        var next = path + "." + subPath;
                        AddPath(next, references);
                        AddPattern(next, part.Pattern, references);
                    }
                    break;
            }
        }

        private void CollectExplicit(ISymbol member, HashSet<string> references, SourceProductionContext? output)
        {
            foreach (var attr in member.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != "TypedXaml.Wpf.DependsOnAttribute") continue;
                var path = attr.ConstructorArguments.FirstOrDefault().Value as string;
                if (path != null && path.Contains("[]"))
                {
                    if (AddItemPath(path, references)) continue;
                    output?.ReportDiagnostic(Diagnostic.Create(ReactiveRule, attr.ApplicationSyntaxReference?.GetSyntax().GetLocation(),
                        $"[DependsOn] path '{path}' on '{member.Name}' must use Collection[].Property with a notifying collection and a readable property on a notifying item."));
                    continue;
                }
                if (path != null && inherited.CanFollow && inherited.Names.Contains(path))
                {
                    references.Add(path);
                    continue;
                }
                if (path != null && AddPath(path, references)) continue;
                output?.ReportDiagnostic(Diagnostic.Create(ReactiveRule, attr.ApplicationSyntaxReference?.GetSyntax().GetLocation(),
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
                    var methodName = i == 1 ? "__Track" + prefix : "__Track_Hop_" + nodes.Count;
                    if (i > 1)
                        while (roots.ContainsKey(methodName.Substring("__Track".Length))) methodName += "_";
                    nodes.Add(prefix, node = new Node(methodName, type));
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
                // Generated state and validation properties are not in this compilation yet.
                if (!reactiveOwners.Contains(current.OriginalDefinition)) continue;
                foreach (var f in current.GetMembers().OfType<IFieldSymbol>())
                    if (!f.IsStatic && !f.IsConst && !f.IsReadOnly && DerivePropertyName(f.Name) == name && IsState(f))
                        return f.Type;
                if (name == "HasErrors" && !ImplementsDataErrorInfo(current) &&
                    current.GetMembers().Any(m => !m.IsStatic && IsState(m) && HasValidationRule(m, validationAttribute)))
                    return boolType;
            }
            if (owner.TypeKind == TypeKind.Interface)
                foreach (var iface in owner.AllInterfaces)
                    foreach (var p in iface.GetMembers(name).OfType<IPropertySymbol>())
                        if (!p.IsStatic && !p.IsIndexer && p.GetMethod?.DeclaredAccessibility == Accessibility.Public)
                            return p.Type;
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
