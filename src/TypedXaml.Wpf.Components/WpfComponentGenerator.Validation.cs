using System.Text;
using Microsoft.CodeAnalysis;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private sealed class StateStorage(ISymbol source, ITypeSymbol type, string name)
    {
        public ISymbol Source { get; } = source;
        public ITypeSymbol Type { get; } = type;
        public string Name { get; } = name;
        public bool IsPartial => Source is IPropertySymbol;
    }

    private static bool HasValidationRule(ISymbol symbol, INamedTypeSymbol? validationAttribute) =>
        validationAttribute is not null && symbol.GetAttributes().Any(a =>
            a.AttributeClass is { } type && Inherits(type, validationAttribute));

    private static void EmitValidation(StringBuilder sb, string ownerType,
        List<(StateStorage Field, string PropertyName)> validated,
        Dictionary<string, ITypeSymbol> roots,
        Dictionary<string, List<string>> dependents,
        Dictionary<string, List<CommandInfo>> dependentCommands)
    {
        const string annotations = "global::System.ComponentModel.DataAnnotations.";
        // DataAnnotations discovers attributes on public properties itself. For the
        // field form, resolve the declared attributes once per closed model type.
        foreach (var (field, property) in validated)
        {
            if (field.IsPartial) continue;
            sb.AppendLine($$"""
                    private static readonly {{annotations}}ValidationAttribute[] __rules_{{property}} =
                        global::System.Linq.Enumerable.ToArray(global::System.Reflection.CustomAttributeExtensions.GetCustomAttributes<{{annotations}}ValidationAttribute>(
                            typeof({{ownerType}}).GetField(nameof(@{{field.Name}}), global::System.Reflection.BindingFlags.Instance |
                                global::System.Reflection.BindingFlags.DeclaredOnly | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.Public)!));
                """);
        }

        sb.AppendLine("""
                private global::System.Collections.Generic.Dictionary<string, string[]>? __stateErrors;
                private global::System.Collections.Generic.List<global::System.ComponentModel.DataAnnotations.ValidationResult>? __validationBuffer;
                public event global::System.EventHandler<global::System.ComponentModel.DataErrorsChangedEventArgs>? ErrorsChanged;

                public bool HasErrors
                {
                    get
                    {
                        __EnsureValidation();
                        return __stateErrors!.Count != 0;
                    }
                }

                public global::System.Collections.IEnumerable GetErrors(string? propertyName)
                {
                    __EnsureValidation();
                    return propertyName is not null && __stateErrors!.TryGetValue(propertyName, out var messages)
                        ? messages : global::System.Array.Empty<string>();
                }

                private void __EnsureValidation()
                {
                    if (__stateErrors is null) __ValidateState(null, false);
                }

                public void ValidateAllProperties() => __ValidateState(null, true);

                private void __ValidateState(string? changed, bool notify)
                {
                    var errors = __stateErrors ??= new global::System.Collections.Generic.Dictionary<string, string[]>();
                    bool hadErrors = errors.Count != 0;
                    // A custom validator can reenter. Only reuse a buffer between passes.
                    var results = __validationBuffer ?? new global::System.Collections.Generic.List<global::System.ComponentModel.DataAnnotations.ValidationResult>();
                    __validationBuffer = null;
                    bool Store(string name)
                    {
                        if (results.Count == 0) return errors.Remove(name);
                        var messages = new string[results.Count];
                        for (int i = 0; i < messages.Length; i++)
                            messages[i] = results[i].ErrorMessage ?? "Invalid value.";
                        results.Clear();
                        if (errors.TryGetValue(name, out var current) && global::System.Linq.Enumerable.SequenceEqual(current, messages)) return false;
                        errors[name] = messages;
                        return true;
                    }
            """);
        foreach (var (field, property) in validated)
        {
            var name = "nameof(@" + property + ")";
            var context = "new " + annotations + "ValidationContext(this) { MemberName = " + name + " }";
            var validate = field.IsPartial
                ? $"TryValidateProperty(this.@{field.Name}, {context}, results)"
                : $"TryValidateValue(this.@{field.Name}, {context}, results, __rules_{property})";
            sb.AppendLine($"        {annotations}Validator.{validate};");
            sb.AppendLine($"        bool changed_{property} = Store({name});");
        }
        // Publish only after all cross-field rules have run. Local flags avoid
        // allocating a list of changed properties for each keystroke.
        sb.AppendLine("        __validationBuffer = results;");
        sb.AppendLine("        if (!notify) return;");
        foreach (var (_, property) in validated)
            sb.AppendLine($"        if (changed_{property}) ErrorsChanged?.Invoke(this, new global::System.ComponentModel.DataErrorsChangedEventArgs(nameof(@{property})));");
        sb.AppendLine("""
                    if (hadErrors == (errors.Count != 0)) return;
                    OnPropertyChanged(nameof(HasErrors));
            """);

        // The setter itself already raises notifications for its own dependents.
        foreach (var dep in dependents["HasErrors"])
            NotifyOnce(dependents.Where(pair => pair.Value.Contains(dep)).Select(pair => pair.Key),
                $"OnPropertyChanged(nameof(@{dep}));");
        foreach (var cmd in dependentCommands["HasErrors"])
            NotifyOnce(dependentCommands.Where(pair => pair.Value.Contains(cmd)).Select(pair => pair.Key),
                $"__cmd_{cmd.PropertyName}?.RaiseCanExecuteChanged();");
        sb.AppendLine("    }");

        void NotifyOnce(IEnumerable<string> members, string call)
        {
            var exclusions = string.Join(" && ", members.Where(name => name != "HasErrors" && roots.ContainsKey(name)).Select(name => $"changed != nameof(@{name})"));
            sb.Append("        ");
            if (exclusions.Length != 0) sb.Append("if (").Append(exclusions).Append(") ");
            sb.AppendLine(call);
        }
    }
}
