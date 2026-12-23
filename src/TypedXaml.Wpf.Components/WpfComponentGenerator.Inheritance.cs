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
    // Base classes raise their own notifications. The derived class follows them by
    // overriding OnPropertyChanged, so its computed properties and guards stay current.
    private sealed class InheritedState
    {
        internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);
        // A guard declared by the base class can read its private fields.
        internal Dictionary<string, string> Fields { get; } = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ITypeSymbol> types = new(StringComparer.Ordinal);
        internal ITypeSymbol? Type(string name) => Names.Contains(name) && types.TryGetValue(name, out var type) ? type : null;
        internal bool HasGeneratedValidation { get; private set; }
        // The base announces its changes, but this class has no way to hear about them.
        internal bool Blocked { get; private set; }
        private string? declaration;
        private string? argument;

        internal bool CanFollow => declaration is not null;

        internal InheritedState(INamedTypeSymbol owner, HashSet<INamedTypeSymbol> reactiveOwners, INamedTypeSymbol? inpc,
            INamedTypeSymbol? validationAttribute, Compilation compilation)
        {
            for (var cur = owner.BaseType; cur is not null; cur = cur.BaseType)
            {
                var def = cur.OriginalDefinition;
                var generated = reactiveOwners.Contains(def) && cur.ContainingType is null && !def.IsFileLocal && IsPartialClass(def);
                // A plain class above a generated one gets the event through its base.
                if (!generated && !cur.AllInterfaces.Contains(inpc, SymbolEqualityComparer.Default) && !GeneratedBase(cur, reactiveOwners)) continue;
                foreach (var property in cur.GetMembers().OfType<IPropertySymbol>())
                    if (!property.IsStatic && !property.IsIndexer && property.GetMethod is not null &&
                        property.DeclaredAccessibility != Accessibility.Private) Add(property.Name, property.Type);
                if (!generated) continue;
                var validated = false;
                foreach (var member in def.GetMembers())
                {
                    if (member.IsStatic || !IsState(member)) continue;
                    validated |= HasValidationRule(member, validationAttribute);
                    if (member is not IFieldSymbol field) continue;
                    var name = DerivePropertyName(field.Name);
                    Add(name, field.Type);
                    if (!Fields.ContainsKey(field.Name)) Fields.Add(field.Name, name);
                }
                if (validated && !ImplementsDataErrorInfo(def))
                {
                    HasGeneratedValidation = true;
                    Names.Add("HasErrors");
                }
            }
            // An override that reads base.Name still depends on what the base announces.
            var baseReads = new HashSet<string>(owner.DeclaringSyntaxReferences.SelectMany(r => r.GetSyntax().DescendantNodes())
                .OfType<MemberAccessExpressionSyntax>().Where(a => a.Expression is BaseExpressionSyntax)
                .Select(a => a.Name.Identifier.ValueText), StringComparer.Ordinal);
            Names.RemoveWhere(name => !owner.GetMembers(name).IsEmpty && !baseReads.Contains(name));
            if (Names.Count != 0 && !Methods(owner, compilation).Any())
            {
                FindOverride(owner, reactiveOwners, compilation);
                Blocked = !CanFollow;
            }

            void Add(string name, ITypeSymbol type)
            {
                Names.Add(name);
                if (!types.ContainsKey(name)) types.Add(name, type);
            }
        }

        private static bool GeneratedBase(INamedTypeSymbol type, HashSet<INamedTypeSymbol> reactiveOwners)
        {
            for (var cur = type.BaseType; cur is not null; cur = cur.BaseType)
                if (reactiveOwners.Contains(cur.OriginalDefinition) && cur.ContainingType is null &&
                    !cur.OriginalDefinition.IsFileLocal && IsPartialClass(cur.OriginalDefinition)) return true;
            return false;
        }

        // A base property can read a virtual member that this class overrides from its own state.
        internal void AddOverrideReaders(INamedTypeSymbol owner, Dictionary<string, HashSet<string>> computed,
            Func<IMethodSymbol, HashSet<string>> readsOf)
        {
            var overrides = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var member in owner.GetMembers())
                if (member is IPropertySymbol { IsOverride: true } && computed.ContainsKey(member.Name))
                    overrides[member.Name] = new HashSet<string>(StringComparer.Ordinal) { member.Name };
                else if (member is IMethodSymbol { IsOverride: true, MethodKind: MethodKind.Ordinary } method && readsOf(method) is { Count: > 0 } reads)
                    overrides[member.Name] = reads;
            if (overrides.Count == 0) return;
            var readers = new List<(string Name, HashSet<string> Reads)>();
            for (var cur = owner.BaseType; cur is not null && cur.DeclaringSyntaxReferences.Length != 0; cur = cur.BaseType)
                foreach (var property in cur.GetMembers().OfType<IPropertySymbol>())
                    if (!property.IsStatic && !property.IsIndexer && property.DeclaredAccessibility != Accessibility.Private &&
                        owner.GetMembers(property.Name).IsEmpty)
                        readers.Add((property.Name, new HashSet<string>(NestedDependencies.Bodies(property, default)
                            .SelectMany(body => body.DescendantNodesAndSelf()).OfType<IdentifierNameSyntax>()
                            .Where(id => id.Parent is not MemberAccessExpressionSyntax access || access.Name != id || access.Expression is ThisExpressionSyntax)
                            .Select(id => id.Identifier.ValueText), StringComparer.Ordinal)));
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var (name, reads) in readers)
                    foreach (var pair in overrides.Where(pair => pair.Key != name && reads.Contains(pair.Key)).ToArray())
                    {
                        if (!computed.TryGetValue(name, out var references)) computed.Add(name, references = new HashSet<string>(StringComparer.Ordinal));
                        foreach (var reference in pair.Value) changed |= references.Add(reference);
                        if (!overrides.ContainsKey(name)) overrides.Add(name, new HashSet<string>(StringComparer.Ordinal) { name });
                    }
            }
        }

        private static IEnumerable<IMethodSymbol> Methods(INamedTypeSymbol type, Compilation compilation) =>
            type.GetMembers("OnPropertyChanged").OfType<IMethodSymbol>().Where(m => !m.IsStatic && !m.IsGenericMethod &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None && (IsName(m) || IsArgs(m)) &&
                m.DeclaredAccessibility switch
                {
                    Accessibility.Private => false,
                    Accessibility.Internal or Accessibility.ProtectedAndInternal => Sees(m, compilation),
                    _ => true
                });

        private static bool Sees(ISymbol member, Compilation compilation) =>
            SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, compilation.Assembly) ||
            member.ContainingAssembly.GivesAccessTo(compilation.Assembly);

        private static bool IsName(IMethodSymbol m) => m.Parameters[0].Type.SpecialType == SpecialType.System_String;
        private static bool IsArgs(IMethodSymbol m) =>
            m.Parameters[0].Type.ToDisplayString().TrimEnd('?') == "System.ComponentModel.PropertyChangedEventArgs";

        private static bool DeclaresOverload(INamedTypeSymbol owner, bool args) =>
            owner.GetMembers("OnPropertyChanged").OfType<IMethodSymbol>().Any(m => !m.IsStatic && !m.IsGenericMethod &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None && (args ? IsArgs(m) : IsName(m)));

        private void FindOverride(INamedTypeSymbol owner, HashSet<INamedTypeSymbol> reactiveOwners, Compilation compilation)
        {
            var ownByName = DeclaresOverload(owner, args: false);
            var ownByArgs = DeclaresOverload(owner, args: true);
            IMethodSymbol? byName = null, byArgs = null;
            var generatedNameBase = false;
            var generatedNameBaseForwards = false;
            for (var cur = owner.BaseType; cur is not null; cur = cur.BaseType)
            {
                // Only the most derived declaration of each overload counts. A sealed or hiding one blocks the rest.
                foreach (var method in Methods(cur, compilation))
                    if (IsName(method)) byName ??= method;
                    else byArgs ??= method;
                if (byName is not null || cur.ContainingType is not null || cur.OriginalDefinition.IsFileLocal ||
                    !reactiveOwners.Contains(cur.OriginalDefinition) || !IsPartialClass(cur.OriginalDefinition) ||
                    HasAccessibleOnPropertyChanged(cur.OriginalDefinition, compilation)) continue;
                generatedNameBase = true;
                generatedNameBaseForwards = HasAccessibleOnPropertyChangedArgs(cur.OriginalDefinition, compilation);
                if (!generatedNameBaseForwards) break;
            }
            // The string overload usually forwards to the one that takes the event arguments, which then sees every change.
            var canArgs = !ownByArgs && byArgs is not null && CanOverride(byArgs);
            var canName = !ownByName && byName is not null && CanOverride(byName);
            var target = generatedNameBase && !generatedNameBaseForwards
                ? null
                : canArgs && (generatedNameBaseForwards || !canName || Forwards(byName!)) ? byArgs : canName ? byName : null;
            if (target is null)
            {
                if (generatedNameBase && !ownByName)
                    Follow("protected", "string? propertyName", "propertyName", "propertyName");
                return;
            }
            var access = target.DeclaredAccessibility switch
            {
                Accessibility.Public => "public",
                Accessibility.ProtectedOrInternal when Sees(target, compilation) => "protected internal",
                Accessibility.Internal => "internal",
                Accessibility.ProtectedAndInternal => "private protected",
                _ => "protected"
            };
            if (SymbolEqualityComparer.Default.Equals(target, byArgs))
            {
                var nullable = target.Parameters[0].NullableAnnotation == NullableAnnotation.Annotated ? "?" : "";
                Follow(access, $"global::System.ComponentModel.PropertyChangedEventArgs{nullable} e", "e?.PropertyName", "e");
                return;
            }
            var parameter = target.Parameters[0];
            var caller = parameter.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CallerMemberNameAttribute");
            // Calls in the derived class use the override's optional value.
            Follow(access, (caller ? "[global::System.Runtime.CompilerServices.CallerMemberName] " : "") + "string? propertyName" +
                (parameter.HasExplicitDefaultValue ? parameter.ExplicitDefaultValue is string text
                    ? " = " + SymbolDisplay.FormatLiteral(text, true) : " = null" : ""), "propertyName", "propertyName!");

            static bool CanOverride(IMethodSymbol method) => (method.IsVirtual || method.IsOverride) && !method.IsSealed && method.ReturnsVoid;
            static bool Forwards(IMethodSymbol method) => method.DeclaringSyntaxReferences.Length == 0 ||
                method.DeclaringSyntaxReferences.Any(r => r.GetSyntax().DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
                    call.Expression is IdentifierNameSyntax { Identifier.ValueText: "OnPropertyChanged" } or
                        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.ValueText: "OnPropertyChanged" }));
        }

        private void Follow(string access, string parameter, string name, string forward)
        {
            declaration = access + " override void OnPropertyChanged(" + parameter + ")";
            argument = name;
            baseArgument = forward;
        }

        private string? baseArgument;

        internal void Emit(StringBuilder sb, Dictionary<string, List<string>> dependents, Dictionary<string, List<CommandInfo>> commands)
        {
            var followed = Names.Where(name => dependents[name].Count + commands[name].Count != 0)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            if (followed.Length == 0 || !CanFollow) return;
            sb.Append("    ").AppendLine(declaration);
            sb.AppendLine("    {");
            sb.Append("        base.OnPropertyChanged(").Append(baseArgument).AppendLine(");");
            sb.Append("        switch (").Append(argument).AppendLine(")");
            sb.AppendLine("        {");
            foreach (var name in followed)
            {
                sb.Append("            case \"").Append(name).AppendLine("\":");
                foreach (var dependent in dependents[name])
                    sb.Append("                OnPropertyChanged(nameof(@").Append(dependent).AppendLine("));");
                Raise(commands[name]);
            }
            // An empty name tells every binding to read again. Commands need their own event.
            var all = followed.SelectMany(name => commands[name]).Distinct().ToArray();
            if (all.Length != 0)
            {
                sb.AppendLine("            case null or \"\":");
                Raise(all);
            }
            sb.AppendLine("        }");
            sb.AppendLine("    }");

            void Raise(IEnumerable<CommandInfo> changed)
            {
                foreach (var command in changed)
                    sb.Append("                __cmd_").Append(command.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
                sb.AppendLine("                break;");
            }
        }
    }

    private static bool IsState(ISymbol member) => member is IFieldSymbol or IPropertySymbol && member.GetAttributes().Any(a =>
        a.AttributeClass?.ToDisplayString() is "TypedXaml.Wpf.ObservableAttribute" or "TypedXaml.Wpf.StateAttribute");

    private static bool HasAttribute(ISymbol member, string name) =>
        member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf." + name);

    // Generated members of a base class are not in this compilation yet.
    private static bool HidesInherited(INamedTypeSymbol owner, string name, HashSet<INamedTypeSymbol> reactiveOwners, Compilation compilation)
    {
        for (var cur = owner.BaseType; cur is not null; cur = cur.BaseType)
        {
            if (cur.GetMembers(name).Any(m => compilation.IsSymbolAccessibleWithin(m, owner))) return true;
            if (reactiveOwners.Contains(cur.OriginalDefinition) && cur.OriginalDefinition.GetMembers().Any(m => m switch
            {
                IFieldSymbol => IsState(m) && DerivePropertyName(m.Name) == name,
                IPropertySymbol => HasAttribute(m, "PropAttribute") && m.Name + "Property" == name,
                IMethodSymbol => HasAttribute(m, "CommandAttribute") && CommandBaseName(m.Name) + "Command" == name,
                _ => false
            })) return true;
        }
        return false;
    }

    private static string CommandBaseName(string method) =>
        method.EndsWith("Async", StringComparison.Ordinal) && method.Length > 5 ? method.Substring(0, method.Length - 5) : method;

    // A member cannot expose a type that its own users cannot name.
    private static bool IsLessAccessible(ITypeSymbol type, INamedTypeSymbol owner)
    {
        var isPublic = owner.DeclaredAccessibility == Accessibility.Public;
        return Hidden(type);

        bool Hidden(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => Hidden(array.ElementType),
            INamedTypeSymbol named => named.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal ||
                isPublic && named.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal ||
                named.TypeArguments.Any(Hidden) || named.ContainingType is { } parent && Hidden(parent),
            _ => false
        };
    }
}
