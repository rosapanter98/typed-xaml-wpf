using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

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
        internal bool HasGeneratedValidation { get; private set; }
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
                if (!generated && !cur.AllInterfaces.Contains(inpc, SymbolEqualityComparer.Default)) continue;
                foreach (var property in cur.GetMembers().OfType<IPropertySymbol>())
                    if (!property.IsStatic && !property.IsIndexer && property.GetMethod is not null &&
                        property.DeclaredAccessibility != Accessibility.Private) Names.Add(property.Name);
                if (!generated) continue;
                var validated = false;
                foreach (var member in def.GetMembers())
                {
                    if (member.IsStatic || !IsState(member)) continue;
                    validated |= HasValidationRule(member, validationAttribute);
                    if (member is not IFieldSymbol field) continue;
                    var name = DerivePropertyName(field.Name);
                    Names.Add(name);
                    if (!Fields.ContainsKey(field.Name)) Fields.Add(field.Name, name);
                }
                if (validated && !def.AllInterfaces.Any(i => i.ToDisplayString() == "System.ComponentModel.INotifyDataErrorInfo"))
                {
                    HasGeneratedValidation = true;
                    Names.Add("HasErrors");
                }
            }
            Names.RemoveWhere(name => !owner.GetMembers(name).IsEmpty);
            if (Names.Count != 0 && !Methods(owner).Any()) FindOverride(owner, reactiveOwners, compilation);
        }

        private static IEnumerable<IMethodSymbol> Methods(INamedTypeSymbol type) =>
            type.GetMembers("OnPropertyChanged").OfType<IMethodSymbol>().Where(m => !m.IsStatic && !m.IsGenericMethod &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None && (IsName(m) || IsArgs(m)));

        private static bool IsName(IMethodSymbol m) => m.Parameters[0].Type.SpecialType == SpecialType.System_String;
        private static bool IsArgs(IMethodSymbol m) =>
            m.Parameters[0].Type.ToDisplayString().TrimEnd('?') == "System.ComponentModel.PropertyChangedEventArgs";

        private void FindOverride(INamedTypeSymbol owner, HashSet<INamedTypeSymbol> reactiveOwners, Compilation compilation)
        {
            var byName = false;
            for (var cur = owner.BaseType; cur is not null; cur = cur.BaseType)
            {
                foreach (var method in Methods(cur).OrderBy(m => IsName(m) ? 0 : 1))
                {
                    if (byName && IsName(method)) continue;
                    byName |= IsName(method);
                    // A fixed string overload can still forward to a virtual overload that takes the event arguments.
                    if (method.IsSealed || !method.IsVirtual && !method.IsOverride) continue;
                    var sameAssembly = SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly);
                    var access = method.DeclaredAccessibility switch
                    {
                        Accessibility.Public => "public",
                        Accessibility.Protected => "protected",
                        Accessibility.ProtectedOrInternal => sameAssembly ? "protected internal" : "protected",
                        Accessibility.Internal when sameAssembly => "internal",
                        Accessibility.ProtectedAndInternal when sameAssembly => "private protected",
                        _ => null
                    };
                    if (access is null) return;
                    if (IsArgs(method))
                    {
                        Follow(access, "global::System.ComponentModel.PropertyChangedEventArgs e", "e.PropertyName", "e");
                        return;
                    }
                    var parameter = method.Parameters[0];
                    var caller = parameter.GetAttributes().Any(a =>
                        a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CallerMemberNameAttribute");
                    // Calls in the derived class use the override's optional value.
                    Follow(access, (caller ? "[global::System.Runtime.CompilerServices.CallerMemberName] " : "") + "string? propertyName" +
                        (parameter.HasExplicitDefaultValue ? parameter.ExplicitDefaultValue is string text
                            ? " = " + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(text, true) : " = null" : ""), "propertyName", "propertyName!");
                    return;
                }
                if (byName || !reactiveOwners.Contains(cur.OriginalDefinition) || !IsPartialClass(cur.OriginalDefinition) ||
                    HasAccessibleOnPropertyChanged(cur.OriginalDefinition, compilation)) continue;
                Follow("protected", "string? propertyName", "propertyName", "propertyName");
                return;
            }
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

    // A public member cannot expose a type that other assemblies cannot name.
    private static bool IsLessAccessible(ITypeSymbol type, INamedTypeSymbol owner)
    {
        return owner.DeclaredAccessibility == Accessibility.Public && Hidden(type);

        static bool Hidden(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => Hidden(array.ElementType),
            INamedTypeSymbol named => named.DeclaredAccessibility is not (Accessibility.Public or Accessibility.NotApplicable) ||
                named.TypeArguments.Any(Hidden) || named.ContainingType is { } parent && Hidden(parent),
            _ => false
        };
    }
}
